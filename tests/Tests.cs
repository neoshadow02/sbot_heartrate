using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

public class MockCPH
{
    public Dictionary<string, object> Globals = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, object> Args = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
    public List<string> Broadcasts = new List<string>();
    public List<string> RunActions = new List<string>();
    public List<string> Logs = new List<string>();

    public bool TryGetArg(string key, out object value) { return Args.TryGetValue(key, out value); }
    public void SetArgument(string key, object value) { Args[key] = value; }
    public T GetGlobalVar<T>(string key, bool persisted = true)
    {
        if (Globals.TryGetValue(key, out object v) && v is T) return (T)v;
        return default(T);
    }
    public void SetGlobalVar(string key, object value, bool persisted = true) { Globals[key] = value; }
    public void WebsocketBroadcastJson(string json) { Broadcasts.Add(json); }
    public bool RunAction(string actionName, bool runImmediately = true) { RunActions.Add(actionName); return true; }
    public void SendMessage(string msg, bool bot = true) { Logs.Add("CHAT: " + msg); }
    public void LogInfo(string msg) { Logs.Add("INFO: " + msg); }
    public void LogWarn(string msg) { Logs.Add("WARN: " + msg); }
    public void LogError(string msg) { Logs.Add("ERROR: " + msg); }
}

public class MockCPHBase
{
    public MockCPH CPH = new MockCPH();
}

public class TestableHeartRate : CPHInline
{
    public string MockOsCulture = "de-DE";
    protected override string GetOsCultureName() { return MockOsCulture; }
    public string TestDetectSystemLanguage() { return DetectSystemLanguage(); }
    public string TestResolveGuiLanguage(string lang) { return ResolveGuiLanguage(lang); }
    public string TestUiText(string key, string lang) { return UiText(key, lang); }
}

public static class Program
{
    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception("ASSERT FAILED: " + msg);
        Console.WriteLine("[PASS] " + msg);
    }

    public static int Main()
    {
        // 1. ANT+ HRM Broadcast Byte 7 parsing
        Assert(CPHInline.TryParseAntHrmBroadcast(new byte[] { 0, 0, 0, 0, 0, 0, 1, 98 }, out int bpm1) && bpm1 == 98, "ANT+ Byte 7 parses 98 BPM");
        Assert(!CPHInline.TryParseAntHrmBroadcast(new byte[] { 0, 0, 0, 0, 0, 0, 1, 0 }, out int _), "ANT+ Byte 7 rejects 0 BPM");
        Assert(!CPHInline.TryParseAntHrmBroadcast(new byte[] { 1, 2, 3 }, out int _), "ANT+ rejects short payload");

        // 2. Network Key Hex parsing (no hardcoded key in source)
        Assert(CPHInline.TryParseAntNetworkKeyHex("01-02-03-04-05-06-07-08", out byte[] k1) && k1.Length == 8 && k1[7] == 0x08, "Network Key Hex parser valid");
        Assert(!CPHInline.TryParseAntNetworkKeyHex("invalid", out byte[] _), "Network Key Hex parser rejects invalid");

        // 3. Zone Classification
        var settings = CPHInline.PluginSettings.CreateDefaults();
        Assert(CPHInline.HeartRateBridgeService.ClassifyZone(58, settings) == "resting", "Zone 58 -> resting");
        Assert(CPHInline.HeartRateBridgeService.ClassifyZone(85, settings) == "normal", "Zone 85 -> normal");
        Assert(CPHInline.HeartRateBridgeService.ClassifyZone(115, settings) == "elevated", "Zone 115 -> elevated");
        Assert(CPHInline.HeartRateBridgeService.ClassifyZone(145, settings) == "high", "Zone 145 -> high");

        // 4. Bridge: Globals, WebSocket JSON format, Follow-up Actions & Cooldowns
        var plugin = new CPHInline();
        var bridge = new CPHInline.HeartRateBridgeService(plugin);
        DateTime t0 = new DateTime(2026, 12, 15, 14, 26, 0, DateTimeKind.Utc);

        bool p1 = bridge.ProcessSample(new CPHInline.HeartRateSample
        {
            DeviceNumber = 42819, SensorName = "Neo", SensorSlug = "primary", IsPrimary = true, Bpm = 98, Connected = true, TimestampUtc = t0
        }, settings);
        Assert(p1, "First sample published");
        Assert((int)plugin.CPH.Globals["sbot_heartrate_bpm"] == 98, "Global sbot_heartrate_bpm == 98");
        Assert((bool)plugin.CPH.Globals["sbot_heartrate_connected"] == true, "Global sbot_heartrate_connected == true");
        Assert((string)plugin.CPH.Globals["sbot_heartrate_zone"] == "normal", "Global sbot_heartrate_zone == normal");
        Assert(plugin.CPH.Broadcasts.Count == 1, "WebSocket broadcast emitted");

        JObject wsObj = JObject.Parse(plugin.CPH.Broadcasts[0]);
        Assert(wsObj["event"].ToString() == "heartrate:update", "WS event == heartrate:update");
        Assert((int)wsObj["data"]["bpm"] == 98 && wsObj["data"]["zone"].ToString() == "normal", "WS payload matches schema");
        Assert(wsObj["data"]["sensorSlug"].ToString() == "primary" && (bool)wsObj["data"]["isPrimary"], "WS multi-sensor metadata present");

        // Throttle check (within 1000ms)
        bool p2 = bridge.ProcessSample(new CPHInline.HeartRateSample
        {
            DeviceNumber = 42819, SensorName = "Neo", SensorSlug = "primary", IsPrimary = true, Bpm = 99, Connected = true, TimestampUtc = t0.AddMilliseconds(300)
        }, settings);
        Assert(!p2, "Rapid update within MinUpdateIntervalMs throttled");

        // High BPM triggers ZoneChanged + ThresholdReached
        bool p3 = bridge.ProcessSample(new CPHInline.HeartRateSample
        {
            DeviceNumber = 42819, SensorName = "Neo", SensorSlug = "primary", IsPrimary = true, Bpm = 148, Connected = true, TimestampUtc = t0.AddSeconds(2)
        }, settings);
        Assert(p3, "High BPM sample published after interval");
        Assert(plugin.CPH.RunActions.Contains("[Heart Rate] - OnHeartRateZoneChanged"), "OnHeartRateZoneChanged triggered");
        Assert(plugin.CPH.RunActions.Contains("[Heart Rate] - OnHeartRateThresholdReached"), "OnHeartRateThresholdReached triggered");

        // 5. Empty default sensors + Multi-Sensor Manager with SimulatedAntTransport (2 sensors + Disconnect + Upsert)
        Assert(settings.SavedSensors.Count == 0, "Default settings have 0 saved sensors (no auto wildcard)");
        var sim = new CPHInline.SimulatedAntTransport();
        var received = new List<CPHInline.HeartRateSample>();
        settings.SavedSensors.Add(new CPHInline.SensorProfile { Name = "Haupt-Sensor", Slug = "primary", DeviceNumber = 42819, AutoConnect = true, IsPrimary = true });
        settings.SavedSensors.Add(new CPHInline.SensorProfile { Name = "Co-Streamer", Slug = "costreamer", DeviceNumber = 19044, AutoConnect = true, IsPrimary = false });
        using (var mgr = new CPHInline.AntPlusHrmManager(sim, s => received.Add(s), null, null, null))
        {
            Assert(mgr.Start(settings, new byte[8], ""), "Multi-sensor manager started");
            sim.InjectBroadcast(0, 42819, 86);
            sim.InjectBroadcast(1, 19044, 134);
            Assert(received.Count == 2 && received[0].Bpm == 86 && received[1].Bpm == 134, "Both sensors received live BPM");
            mgr.DisconnectSensor(19044);
            Assert(received.Count == 3 && !received[2].Connected, "DisconnectSensor emits connected=false");
            // Ensure disconnected sensor stays disconnected even if Start/reconnect runs
            Assert(mgr.Start(settings, new byte[8], ""), "Manager restart preserves manual disconnect");
            sim.InjectBroadcast(1, 19044, 140);
            Assert(received.Count == 3, "Manually disconnected sensor does not auto-reconnect");
            // Upsert sensor (rename + ID change)
            var updated = new CPHInline.SensorProfile { Name = "Brustgurt Neu", Slug = CPHInline.MakeUniqueSlug("Brustgurt Neu", settings.SavedSensors), DeviceNumber = 55555, AutoConnect = true, IsPrimary = true };
            mgr.UpsertSensor(42819, updated, true);
            sim.InjectBroadcast(0, 55555, 112);
            Assert(received.Count >= 4 && received[received.Count - 1].DeviceNumber == 55555 && received[received.Count - 1].Bpm == 112, "UpsertSensor reconnects with new ID");
        }
        Assert(CPHInline.MakeUniqueSlug("Co-Streamer", settings.SavedSensors) == "co_streamer", "MakeUniqueSlug sanitizes name");
        Assert(CPHInline.MakeUniqueSlug("Primary", settings.SavedSensors) == "primary_2", "MakeUniqueSlug deduplicates existing slug");

        // 6. OS language auto-detection & custom->en GUI base
        var i18nSut = new TestableHeartRate();
        var langCases = new Dictionary<string, string>
        {
            ["de-DE"] = "de", ["en-US"] = "en", ["es-ES"] = "es", ["fr-FR"] = "fr",
            ["pt-BR"] = "pt-br", ["pt-PT"] = "pt-br", ["tr-TR"] = "tr", ["nl-NL"] = "nl",
            ["pl-PL"] = "pl", ["ja-JP"] = "en"
        };
        foreach (var kv in langCases)
        {
            i18nSut.MockOsCulture = kv.Key;
            Assert(i18nSut.TestDetectSystemLanguage() == kv.Value, "OS culture " + kv.Key + " -> " + kv.Value);
        }
        Assert(i18nSut.TestResolveGuiLanguage("custom") == "en", "custom GUI base must be en");
        Assert(i18nSut.TestUiText("btn_save", "custom") == "💾 Save", "custom GUI Save button must be English");
        Assert(i18nSut.TestUiText("btn_save", "fr") == "💾 Enregistrer", "French GUI Save button must be French");

        Console.WriteLine("ALL TESTS PASSED!");
        return 0;
    }
}
