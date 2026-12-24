// =============================================================================
// sbot_heartrate — ANT+ Multi-Sensor Heart Rate Monitor Plugin for Streamer.bot
// Compatible with: C# 7.3 / .NET Framework 4.8 (Streamer.bot v1.0.7+)
// License: Apache-2.0
//
// Architecture:
//   1. ANT+ Multi-Sensor Reader (IAntPlusTransport, AntManagedReflectionTransport,
//      SimulatedAntTransport, AntPlusHrmManager — up to 8 HRM channels/stick,
//      Device Type 120, RF 57, Period 8070, Byte 7 Computed Heart Rate BPM).
//   2. Streamer.bot Bridge & State Manager (HeartRateBridgeService — change/
//      throttle filter, persistent Global Variables, OnHeartRateUpdated,
//      cooldown-protected OnHeartRateZoneChanged & OnHeartRateThresholdReached,
//      Custom WebSocket JSON broadcast).
//   3. Configuration, Persistence, i18n (8 languages + custom), Dual-Channel
//      GitHub Updater (stable/dev + SHA256SUMS + Rollback) & WPF Dark-Mode GUI.
// =============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

public class CPHInline
{
    // -------------------------------------------------------------------------
    // PLUGIN METADATA & CONSTANTS
    // -------------------------------------------------------------------------
    private const string ScriptVersion = "1.1.1";
    private const string BuiltDevSha = "";
    private const string DefaultUpdateChannel = "dev";
    private const bool RequireSha256Verification = true;
    private const string LogTag = "[Heart Rate]";
    private const string GlobalPrefix = "sbot_heartrate_";
    private const string GitHubRepoOwner = "neoshadow02";
    private const string GitHubRepoName = "sbot_heartrate";
    private const string GitHubRepoUrl = "https://github.com/" + GitHubRepoOwner + "/" + GitHubRepoName;
    private const string GitHubLatestReleaseUrl = "https://api.github.com/repos/" + GitHubRepoOwner + "/" + GitHubRepoName + "/releases/latest";
    private const string GitHubDevCommitUrl = "https://api.github.com/repos/" + GitHubRepoOwner + "/" + GitHubRepoName + "/commits/dev";
    private const string GitHubDevCommitsListUrl = "https://api.github.com/repos/" + GitHubRepoOwner + "/" + GitHubRepoName + "/commits?sha=dev&per_page=15";
    private const string GitHubReleasesListUrl = "https://api.github.com/repos/" + GitHubRepoOwner + "/" + GitHubRepoName + "/releases?per_page=10";
    private const string GitHubReleasesFallbackUrl = "https://github.com/" + GitHubRepoOwner + "/" + GitHubRepoName + "/releases/latest";
    private const string GitHubDevBranchUrl = "https://github.com/" + GitHubRepoOwner + "/" + GitHubRepoName + "/tree/dev";
    private const string GitHubReleaseUrlPrefix = "https://github.com/" + GitHubRepoOwner + "/" + GitHubRepoName + "/";
    private const string GitHubRawFileUrlTemplate = "https://raw.githubusercontent.com/" + GitHubRepoOwner + "/" + GitHubRepoName + "/{0}/{1}";

    private const string PluginsRootFolderName = "plugins";
    private const string PluginDataFolderName = "data";
    private const string PluginBackupsFolderName = "backups";
    private const string PluginUpdatesFolderName = "updates";
    private const string PluginLibFolderName = "lib";
    private const string PluginSettingsFileName = "settings.json";
    private const string PluginReadmeLinkFileName = "readme.lnk";
    private const string PluginReadmeUrlFallbackFileName = "readme.url";
    private const string GitHubTokenFileName = "github_token.txt";
    private const string AntNetworkKeyFileName = "ant_network_key.txt";
    private const string GitHubTokenEnvVar = "SBOT_HEARTRATE_GITHUB_TOKEN";
    private const string Sha256SumsFileName = "SHA256SUMS";

    private const int MaxSettingsBackups = 10;
    private const int MaxAntChannels = 8;
    private const int UpdateCheckIntervalHours = 24;
    private const int ManualUpdateCooldownSeconds = 15;
    private const int UpdateCheckTimeoutMs = 8000;
    private const int UpdateDownloadTimeoutMs = 15000;
    private const int MaxChatMessageLength = 490;
    private const int MaxReleaseJsonBytes = 512 * 1024;
    private const int MaxSha256SumsBytes = 64 * 1024;
    private const int MaxImportDownloadBytes = 2 * 1024 * 1024;
    private const int MaxImportDecompressedBytes = 4 * 1024 * 1024;

    // Standard Global Variables (sbot_heartrate_*)
    private const string VarLanguage = GlobalPrefix + "hrLanguage";
    private const string VarCheckForUpdates = GlobalPrefix + "hrCheckForUpdates";
    private const string VarUpdateNotifyChat = GlobalPrefix + "hrUpdateNotifyChat";
    private const string VarUpdateChannel = GlobalPrefix + "hrUpdateChannel";
    private const string VarScriptVersion = GlobalPrefix + "script_version";
    private const string VarLatestVersion = GlobalPrefix + "latest_version";
    private const string VarUpdateAvailable = GlobalPrefix + "update_available";
    private const string VarLastUpdateCheckIso = GlobalPrefix + "last_update_check_iso";
    private const string VarLastManualUpdateIso = GlobalPrefix + "last_manual_update_iso";
    private const string VarInstalledDevSha = GlobalPrefix + "installed_dev_sha";
    private const string VarLastDownloadedDevSha = GlobalPrefix + "last_downloaded_dev_sha";
    private const string VarLatestDevSha = GlobalPrefix + "latest_dev_sha";

    // Default Heart Rate Output Global Variables (overridable via settings.json or Set Argument)
    private const string VarDefaultBpm = GlobalPrefix + "bpm";
    private const string VarDefaultConnected = GlobalPrefix + "connected";
    private const string VarDefaultZone = GlobalPrefix + "zone";
    private const string VarDefaultLastUpdate = GlobalPrefix + "last_update";

    private static readonly object StateLock = new object();
    private static readonly object GuiLock = new object();
    private static Window ActiveGuiWindow;
    private static PluginSettings CachedSettings;
    private static DateTime CachedSettingsWriteUtc = DateTime.MinValue;
    private static string CachedSettingsPath = "";

    public class ScanDiscoveredSensor
    {
        public ushort DeviceNumber { get; set; }
        public string Name { get; set; }
        public string Mode { get; set; }
        public int LastBpm { get; set; }
        public string DevicePath { get; set; }
        public DateTime LastSeenUtc { get; set; }
    }

    private static AntPlusHrmManager SharedManager;
    private static BleHeartRateMonitor SharedBleMonitor;
    private static HeartRateBridgeService SharedBridge;
    private static readonly Dictionary<ushort, ScanDiscoveredSensor> ScanDiscoveredSensors = new Dictionary<ushort, ScanDiscoveredSensor>();
    private static ushort LastScanDiscoveredId;
    private static int LastScanDiscoveredBpm;
    private static int LastScanDiscoveredSeq;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly Regex StrictTagNameRegex = new Regex(@"^[vV]?\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex StrictCleanVersionRegex = new Regex(@"^\d+\.\d+(?:\.\d+){0,2}$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex StrictCommitShaRegex = new Regex(@"^[0-9a-fA-F]{7,64}$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex StrictUpdateFolderNameRegex = new Regex(@"^(?:\d+\.\d+(?:\.\d+){0,2}|dev-[0-9a-fA-F]{7,12})$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex SlugCleanupRegex = new Regex(@"[^a-z0-9_]+", RegexOptions.Compiled, RegexTimeout);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    // =========================================================================
    // 1. SETTINGS & SENSOR PROFILE MODELS
    // =========================================================================
    public class SensorProfile
    {
        public string Name { get; set; }
        public string Slug { get; set; }
        public ushort DeviceNumber { get; set; }
        public byte TransmissionType { get; set; }
        public bool AutoConnect { get; set; }
        public bool IsPrimary { get; set; }

        public SensorProfile()
        {
            Name = "Haupt-Sensor";
            Slug = "primary";
            DeviceNumber = 0;
            TransmissionType = 0;
            AutoConnect = true;
            IsPrimary = true;
        }

        public SensorProfile Clone()
        {
            return new SensorProfile
            {
                Name = Name ?? "Sensor",
                Slug = Slug ?? "sensor",
                DeviceNumber = DeviceNumber,
                TransmissionType = TransmissionType,
                AutoConnect = AutoConnect,
                IsPrimary = IsPrimary
            };
        }
    }

    public class PluginSettings
    {
        // Standard sbot_* fields
        public string Language { get; set; }
        public Dictionary<string, string> CustomMessages { get; set; }
        public string UpdateChannel { get; set; }
        public bool CheckForUpdates { get; set; }
        public bool UpdateNotifyChat { get; set; }
        public bool DebugMode { get; set; }

        // Connection Mode ("ant" or "ble") & ANT+ Stick Transport
        public string ConnectionMode { get; set; }
        public byte UsbDeviceNumber { get; set; }
        public uint BaudRate { get; set; }
        public byte DeviceType { get; set; }
        public byte RfFrequency { get; set; }
        public ushort ChannelPeriod { get; set; }
        public int ReconnectDelayMs { get; set; }
        public int SignalTimeoutMs { get; set; }
        public bool AutoReconnect { get; set; }
        public bool AutoStartOnLaunch { get; set; }
        public string LibDirectory { get; set; }
        public List<SensorProfile> SavedSensors { get; set; }

        // Streamer.bot Bridge & Output Variable Names
        public int MinUpdateIntervalMs { get; set; }
        public string VarBpmName { get; set; }
        public string VarConnectedName { get; set; }
        public string VarZoneName { get; set; }
        public string VarLastUpdateName { get; set; }

        // Zones & Thresholds
        public int ZoneNormalMin { get; set; }
        public int ZoneElevatedMin { get; set; }
        public int ZoneHighMin { get; set; }
        public int AlertThresholdBpm { get; set; }
        public int ZoneChangeCooldownSec { get; set; }
        public int ThresholdCooldownSec { get; set; }

        // Actions & WebSocket
        public string ActionOnUpdated { get; set; }
        public string ActionOnZoneChanged { get; set; }
        public string ActionOnThresholdReached { get; set; }
        public bool EnableWebSocketBroadcast { get; set; }
        public string WebSocketEventName { get; set; }

        public PluginSettings()
        {
            Language = "";
            CustomMessages = new Dictionary<string, string>(StringComparer.Ordinal);
            UpdateChannel = DefaultUpdateChannel;
            CheckForUpdates = true;
            UpdateNotifyChat = true;
            DebugMode = false;

            ConnectionMode = "ant";
            UsbDeviceNumber = 0;
            BaudRate = 57600;
            DeviceType = 120;
            RfFrequency = 57;
            ChannelPeriod = 8070;
            ReconnectDelayMs = 5000;
            SignalTimeoutMs = 10000;
            AutoReconnect = true;
            AutoStartOnLaunch = false;
            LibDirectory = @".\lib";
            SavedSensors = new List<SensorProfile>();

            MinUpdateIntervalMs = 1000;
            VarBpmName = VarDefaultBpm;
            VarConnectedName = VarDefaultConnected;
            VarZoneName = VarDefaultZone;
            VarLastUpdateName = VarDefaultLastUpdate;

            ZoneNormalMin = 70;
            ZoneElevatedMin = 100;
            ZoneHighMin = 130;
            AlertThresholdBpm = 140;
            ZoneChangeCooldownSec = 15;
            ThresholdCooldownSec = 30;

            ActionOnUpdated = "[Heart Rate] - OnHeartRateUpdated";
            ActionOnZoneChanged = "[Heart Rate] - OnHeartRateZoneChanged";
            ActionOnThresholdReached = "[Heart Rate] - OnHeartRateThresholdReached";
            EnableWebSocketBroadcast = true;
            WebSocketEventName = "heartrate:update";
        }

        public static PluginSettings CreateDefaults()
        {
            return new PluginSettings();
        }

        public PluginSettings Clone()
        {
            var copy = new PluginSettings
            {
                Language = Language,
                UpdateChannel = UpdateChannel,
                CheckForUpdates = CheckForUpdates,
                UpdateNotifyChat = UpdateNotifyChat,
                DebugMode = DebugMode,
                ConnectionMode = ConnectionMode,
                UsbDeviceNumber = UsbDeviceNumber,
                BaudRate = BaudRate,
                DeviceType = DeviceType,
                RfFrequency = RfFrequency,
                ChannelPeriod = ChannelPeriod,
                ReconnectDelayMs = ReconnectDelayMs,
                SignalTimeoutMs = SignalTimeoutMs,
                AutoReconnect = AutoReconnect,
                AutoStartOnLaunch = AutoStartOnLaunch,
                LibDirectory = LibDirectory,
                MinUpdateIntervalMs = MinUpdateIntervalMs,
                VarBpmName = VarBpmName,
                VarConnectedName = VarConnectedName,
                VarZoneName = VarZoneName,
                VarLastUpdateName = VarLastUpdateName,
                ZoneNormalMin = ZoneNormalMin,
                ZoneElevatedMin = ZoneElevatedMin,
                ZoneHighMin = ZoneHighMin,
                AlertThresholdBpm = AlertThresholdBpm,
                ZoneChangeCooldownSec = ZoneChangeCooldownSec,
                ThresholdCooldownSec = ThresholdCooldownSec,
                ActionOnUpdated = ActionOnUpdated,
                ActionOnZoneChanged = ActionOnZoneChanged,
                ActionOnThresholdReached = ActionOnThresholdReached,
                EnableWebSocketBroadcast = EnableWebSocketBroadcast,
                WebSocketEventName = WebSocketEventName,
                CustomMessages = new Dictionary<string, string>(StringComparer.Ordinal),
                SavedSensors = new List<SensorProfile>()
            };

            if (CustomMessages != null)
            {
                foreach (var kv in CustomMessages)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        copy.CustomMessages[kv.Key] = kv.Value ?? "";
                }
            }

            if (SavedSensors != null)
            {
                for (int i = 0; i < SavedSensors.Count; i++)
                {
                    if (SavedSensors[i] != null)
                        copy.SavedSensors.Add(SavedSensors[i].Clone());
                }
            }
            return copy;
        }
    }

    // =========================================================================
    // 2. ANT+ DATA & TRANSPORT ABSTRACTION (MODULAR READER)
    // =========================================================================
    public class HeartRateSample
    {
        public ushort DeviceNumber { get; set; }
        public string SensorName { get; set; }
        public string SensorSlug { get; set; }
        public bool IsPrimary { get; set; }
        public int Bpm { get; set; }
        public bool Connected { get; set; }
        public DateTime TimestampUtc { get; set; }
    }

    public class SensorRuntimeState
    {
        public ushort DeviceNumber { get; set; }
        public string Name { get; set; }
        public string Slug { get; set; }
        public bool IsPrimary { get; set; }
        public int ChannelNumber { get; set; }
        public int LastBpm { get; set; }
        public bool Connected { get; set; }
        public bool ManuallyDisconnected { get; set; }
        public string LastZone { get; set; }
        public DateTime LastPacketUtc { get; set; }
        public DateTime LastPublishedUtc { get; set; }
        public DateTime LastZoneTriggerUtc { get; set; }
        public DateTime LastThresholdTriggerUtc { get; set; }
    }

    public class AntBroadcastEventArgs : EventArgs
    {
        public int ChannelNumber { get; set; }
        public ushort DeviceNumber { get; set; }
        public byte TransmissionType { get; set; }
        public byte[] Payload { get; set; }
    }

    public interface IAntPlusTransport : IDisposable
    {
        bool IsInitialized { get; }
        string StatusText { get; }
        event EventHandler<AntBroadcastEventArgs> BroadcastReceived;
        event EventHandler<string> TransportError;
        bool Initialize(byte usbDeviceNumber, uint baudRate, byte[] networkKey, string libDir);
        bool OpenHrmChannel(int channelNumber, ushort deviceNumber, byte deviceType, byte transmissionType, byte rfFreq, ushort period);
        void CloseChannel(int channelNumber);
    }

    // Parses standard ANT+ HRM broadcast packet (8 bytes): Byte 7 = Computed Heart Rate (BPM)
    public static bool TryParseAntHrmBroadcast(byte[] payload, out int bpm)
    {
        bpm = 0;
        if (payload == null || payload.Length < 8)
            return false;
        int rawBpm = payload[7];
        if (rawBpm <= 0 || rawBpm > 250)
            return false;
        bpm = rawBpm;
        return true;
    }

    public static bool TryParseAntNetworkKeyHex(string hex, out byte[] keyBytes)
    {
        keyBytes = null;
        if (string.IsNullOrWhiteSpace(hex))
            return false;
        string cleaned = hex.Trim().Replace("-", "").Replace(":", "").Replace(",", "").Replace(" ", "").Replace("\t", "").Replace("\r", "").Replace("\n", "").Replace("\"", "").Replace("'", "").Replace("0x", "").Replace("0X", "");
        if (cleaned.Length != 16)
            return false;
        byte[] result = new byte[8];
        for (int i = 0; i < 8; i++)
        {
            if (!byte.TryParse(cleaned.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result[i]))
                return false;
        }
        keyBytes = result;
        return true;
    }

    // Dynamic reflection transport for official Dynastream ANT_Managed_Library.dll
    // Allows import.sb to compile cleanly in Streamer.bot even before SDK DLLs are placed in plugins\sbot_heartrate\lib\.
    public class AntManagedReflectionTransport : IAntPlusTransport
    {
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logWarn;
        private object _antDevice;
        private Assembly _antAssembly;
        private readonly Dictionary<int, object> _channels = new Dictionary<int, object>();
        private readonly Dictionary<int, ushort> _channelDeviceHint = new Dictionary<int, ushort>();
        private readonly object _lock = new object();

        public bool IsInitialized { get; private set; }
        public string StatusText { get; private set; }
        public event EventHandler<AntBroadcastEventArgs> BroadcastReceived;
        public event EventHandler<string> TransportError;

        public AntManagedReflectionTransport(Action<string> logInfo, Action<string> logWarn)
        {
            _logInfo = logInfo ?? delegate { };
            _logWarn = logWarn ?? delegate { };
            StatusText = "Nicht initialisiert";
        }

        public static bool CheckSdkDllsPresent(string libDir, out string details)
        {
            var missing = new List<string>();
            bool hasManaged = (!string.IsNullOrEmpty(libDir) && (File.Exists(Path.Combine(libDir, "ANT_NET.dll")) || File.Exists(Path.Combine(libDir, "ANT_Managed_Library.dll"))))
                || File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ANT_NET.dll"))
                || File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ANT_Managed_Library.dll"));
            if (!hasManaged) missing.Add("ANT_NET.dll (oder ANT_Managed_Library.dll)");

            bool hasWrapped = (!string.IsNullOrEmpty(libDir) && File.Exists(Path.Combine(libDir, "ANT_WrappedLib.dll")))
                || File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ANT_WrappedLib.dll"));
            if (!hasWrapped) missing.Add("ANT_WrappedLib.dll");

            if (missing.Count == 0)
            {
                string managedName = ((!string.IsNullOrEmpty(libDir) && File.Exists(Path.Combine(libDir, "ANT_NET.dll"))) || File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ANT_NET.dll")))
                    ? "ANT_NET.dll" : "ANT_Managed_Library.dll";
                details = "OK (" + managedName + " & ANT_WrappedLib.dll gefunden)";
                return true;
            }
            details = "Fehlt: " + string.Join(", ", missing.ToArray());
            return false;
        }

        public bool Initialize(byte usbDeviceNumber, uint baudRate, byte[] networkKey, string libDir)
        {
            lock (_lock)
            {
                try
                {
                    DisposeInternal();
                    if (networkKey == null || networkKey.Length != 8)
                    {
                        StatusText = "ANT+ Network Key fehlt (siehe GUI → Sensoren & ANT+)";
                        OnError(StatusText);
                        return false;
                    }

                    string managedPath = ResolveManagedDllPath(libDir);
                    if (string.IsNullOrEmpty(managedPath))
                    {
                        StatusText = "ANT_NET.dll / ANT_Managed_Library.dll nicht gefunden (bitte in plugins\\sbot_heartrate\\lib\\ ablegen)";
                        OnError(StatusText);
                        return false;
                    }

                    string dllDir = Path.GetDirectoryName(managedPath);
                    if (!string.IsNullOrEmpty(dllDir))
                    {
                        try { SetDllDirectory(dllDir); } catch { }
                    }

                    _antAssembly = Assembly.LoadFrom(managedPath);
                    Type devType = _antAssembly.GetType("ANT_Managed_Library.ANT_Device");
                    if (devType == null)
                    {
                        StatusText = "ANT_Managed_Library.ANT_Device Typ nicht gefunden";
                        OnError(StatusText);
                        return false;
                    }

                    _antDevice = Activator.CreateInstance(devType, new object[] { usbDeviceNumber, baudRate });
                    InvokeMethod(_antDevice, "ResetSystem", new object[] { (uint)500 });
                    InvokeMethod(_antDevice, "setNetworkKey", new object[] { (byte)0, networkKey, (uint)500 });
                    // Enable extended messages so wildcard scan can read Channel ID (DeviceNumber)
                    TryInvokeMethod(_antDevice, "enableRxExtendedMessages", new object[] { true, (uint)500 });

                    IsInitialized = true;
                    StatusText = "Aktiv (USB #" + usbDeviceNumber + ")";
                    _logInfo("ANT+ USB-Stick #" + usbDeviceNumber + " initialisiert.");
                    return true;
                }
                catch (Exception ex)
                {
                    string msg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                    StatusText = "USB-Fehler: " + msg;
                    OnError(StatusText);
                    DisposeInternal();
                    return false;
                }
            }
        }

        public bool OpenHrmChannel(int channelNumber, ushort deviceNumber, byte deviceType, byte transmissionType, byte rfFreq, ushort period)
        {
            lock (_lock)
            {
                if (!IsInitialized || _antDevice == null || _antAssembly == null)
                    return false;
                try
                {
                    CloseChannelInternal(channelNumber);
                    object ch = InvokeMethod(_antDevice, "getChannel", new object[] { channelNumber });
                    if (ch == null)
                        return false;

                    Type channelTypeEnum = _antAssembly.GetType("ANT_Managed_Library.ANT_ReferenceLibrary+ChannelType");
                    object slaveType = Enum.Parse(channelTypeEnum, "BASE_Slave_Receive_0x00");

                    InvokeMethod(ch, "assignChannel", new object[] { slaveType, (byte)0, (uint)500 });
                    InvokeMethod(ch, "setChannelID", new object[] { deviceNumber, false, deviceType, transmissionType, (uint)500 });
                    InvokeMethod(ch, "setChannelPeriod", new object[] { period, (uint)500 });
                    InvokeMethod(ch, "setChannelFreq", new object[] { rfFreq, (uint)500 });
                    InvokeMethod(ch, "setChannelSearchTimeout", new object[] { (byte)255, (uint)500 });

                    // Subscribe to channelResponse event dynamically
                    EventInfo ev = ch.GetType().GetEvent("channelResponse");
                    if (ev != null)
                    {
                        MethodInfo handlerMethod = typeof(AntManagedReflectionTransport).GetMethod("OnRawChannelResponse", BindingFlags.Instance | BindingFlags.NonPublic);
                        Delegate del = Delegate.CreateDelegate(ev.EventHandlerType, this, handlerMethod);
                        ev.AddEventHandler(ch, del);
                    }

                    InvokeMethod(ch, "openChannel", new object[] { (uint)500 });
                    _channels[channelNumber] = ch;
                    _channelDeviceHint[channelNumber] = deviceNumber;
                    _logInfo("ANT+ Kanal #" + channelNumber + " geöffnet (DeviceNumber=" + deviceNumber + ", Type=" + deviceType + ").");
                    return true;
                }
                catch (Exception ex)
                {
                    string msg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                    _logWarn("Kanal #" + channelNumber + " Fehler: " + msg);
                    return false;
                }
            }
        }

        private void OnRawChannelResponse(object response)
        {
            if (response == null) return;
            try
            {
                Type respType = response.GetType();
                FieldInfo idField = respType.GetField("responseID");
                byte responseId = idField != null ? Convert.ToByte(idField.GetValue(response), CultureInfo.InvariantCulture) : (byte)0;
                // 0x4E = BROADCAST_DATA, 0x4F = ACKNOWLEDGED_DATA
                if (responseId != 0x4E && responseId != 0x4F)
                    return;

                FieldInfo chField = respType.GetField("antChannel");
                int chNum = chField != null ? Convert.ToInt32(chField.GetValue(response), CultureInfo.InvariantCulture) : 0;

                MethodInfo getPayload = respType.GetMethod("getDataPayload");
                byte[] payload = getPayload != null ? (byte[])getPayload.Invoke(response, null) : null;
                if (payload == null || payload.Length < 8)
                    return;

                ushort devNum = 0;
                byte transType = 0;
                MethodInfo isExt = respType.GetMethod("isExtended");
                if (isExt != null && Convert.ToBoolean(isExt.Invoke(response, null), CultureInfo.InvariantCulture))
                {
                    MethodInfo getDevId = respType.GetMethod("getDeviceIDfromExt");
                    object devIdObj = getDevId != null ? getDevId.Invoke(response, null) : null;
                    if (devIdObj != null)
                    {
                        FieldInfo dnField = devIdObj.GetType().GetField("deviceNumber");
                        FieldInfo ttField = devIdObj.GetType().GetField("transmissionTypeID");
                        if (dnField != null) devNum = Convert.ToUInt16(dnField.GetValue(devIdObj), CultureInfo.InvariantCulture);
                        if (ttField != null) transType = Convert.ToByte(ttField.GetValue(devIdObj), CultureInfo.InvariantCulture);
                    }
                }
                if (devNum == 0)
                {
                    // Fallback: query channel ID directly if extended messages did not include DeviceNumber
                    object chObj = null;
                    lock (_lock)
                    {
                        _channels.TryGetValue(chNum, out chObj);
                    }
                    if (chObj != null)
                    {
                        try
                        {
                            object chIdObj = InvokeMethod(chObj, "requestID", new object[] { (uint)250 });
                            if (chIdObj != null)
                            {
                                FieldInfo dnField = chIdObj.GetType().GetField("deviceNumber");
                                FieldInfo ttField = chIdObj.GetType().GetField("transmissionTypeID");
                                if (dnField != null) devNum = Convert.ToUInt16(dnField.GetValue(chIdObj), CultureInfo.InvariantCulture);
                                if (ttField != null) transType = Convert.ToByte(ttField.GetValue(chIdObj), CultureInfo.InvariantCulture);
                            }
                        }
                        catch { }
                    }
                }
                if (devNum == 0)
                {
                    lock (_lock)
                    {
                        if (_channelDeviceHint.TryGetValue(chNum, out ushort hint))
                            devNum = hint;
                    }
                }

                EventHandler<AntBroadcastEventArgs> handler = BroadcastReceived;
                if (handler != null)
                {
                    handler(this, new AntBroadcastEventArgs
                    {
                        ChannelNumber = chNum,
                        DeviceNumber = devNum,
                        TransmissionType = transType,
                        Payload = payload
                    });
                }
            }
            catch { }
        }

        public void CloseChannel(int channelNumber)
        {
            lock (_lock)
            {
                CloseChannelInternal(channelNumber);
            }
        }

        private void CloseChannelInternal(int channelNumber)
        {
            if (_channels.TryGetValue(channelNumber, out object ch))
            {
                TryInvokeMethod(ch, "closeChannel", new object[] { (uint)500 });
                TryInvokeMethod(ch, "unassignChannel", new object[] { (uint)500 });
                _channels.Remove(channelNumber);
                _channelDeviceHint.Remove(channelNumber);
            }
        }

        private string ResolveManagedDllPath(string libDir)
        {
            string[] names = new string[] { "ANT_NET.dll", "ANT_Managed_Library.dll" };
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.IsNullOrEmpty(libDir))
                {
                    string candidate = Path.Combine(libDir, names[i]);
                    if (File.Exists(candidate)) return candidate;
                }
                string baseCandidate = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, names[i]);
                if (File.Exists(baseCandidate)) return baseCandidate;
            }
            return null;
        }

        private static object InvokeMethod(object target, string name, object[] args)
        {
            Type t = target.GetType();
            MethodInfo[] methods = t.GetMethods(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < methods.Length; i++)
            {
                if (methods[i].Name != name) continue;
                ParameterInfo[] ps = methods[i].GetParameters();
                if (ps.Length == args.Length)
                    return methods[i].Invoke(target, args);
            }
            throw new MissingMethodException(t.FullName, name);
        }

        private static void TryInvokeMethod(object target, string name, object[] args)
        {
            try { InvokeMethod(target, name, args); } catch { }
        }

        private void OnError(string message)
        {
            EventHandler<string> h = TransportError;
            if (h != null) h(this, message);
        }

        private void DisposeInternal()
        {
            try
            {
                var keys = new List<int>(_channels.Keys);
                for (int i = 0; i < keys.Count; i++)
                    CloseChannelInternal(keys[i]);
            }
            catch { }
            try
            {
                IDisposable d = _antDevice as IDisposable;
                if (d != null) d.Dispose();
            }
            catch { }
            _antDevice = null;
            IsInitialized = false;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                DisposeInternal();
                StatusText = "Gestoppt";
            }
        }
    }

    // Simulated ANT+ transport for GUI Live-Simulator & automated unit tests
    public class SimulatedAntTransport : IAntPlusTransport
    {
        public bool IsInitialized { get; private set; }
        public string StatusText { get; private set; }
        public event EventHandler<AntBroadcastEventArgs> BroadcastReceived;
        public event EventHandler<string> TransportError;
        private readonly Dictionary<int, ushort> _openChannels = new Dictionary<int, ushort>();

        public SimulatedAntTransport() { StatusText = "Simulator bereit"; }

        public bool Initialize(byte usbDeviceNumber, uint baudRate, byte[] networkKey, string libDir)
        {
            IsInitialized = true;
            StatusText = "Simulator aktiv";
            return true;
        }

        public bool OpenHrmChannel(int channelNumber, ushort deviceNumber, byte deviceType, byte transmissionType, byte rfFreq, ushort period)
        {
            _openChannels[channelNumber] = deviceNumber;
            return true;
        }

        public void CloseChannel(int channelNumber)
        {
            _openChannels.Remove(channelNumber);
        }

        public void InjectBroadcast(int channelNumber, ushort deviceNumber, byte bpm)
        {
            byte[] payload = new byte[] { 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x01, bpm };
            EventHandler<AntBroadcastEventArgs> h = BroadcastReceived;
            if (h != null)
            {
                h(this, new AntBroadcastEventArgs
                {
                    ChannelNumber = channelNumber,
                    DeviceNumber = deviceNumber,
                    TransmissionType = 1,
                    Payload = payload
                });
            }
        }

        public void Dispose()
        {
            _openChannels.Clear();
            IsInitialized = false;
            StatusText = "Simulator gestoppt";
        }
    }

    // Helper: detect 32-bit (x86) PE DLL so 64-bit Streamer.bot automatically uses the x86 bridge helper
    public static bool IsPe32BitDll(string dllPath)
    {
        try
        {
            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath)) return false;
            using (var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var br = new BinaryReader(fs))
            {
                if (fs.Length < 0x44) return false;
                fs.Seek(0x3C, SeekOrigin.Begin);
                int peOffset = br.ReadInt32();
                if (peOffset <= 0 || peOffset + 6 > fs.Length) return false;
                fs.Seek(peOffset + 4, SeekOrigin.Begin);
                ushort machine = br.ReadUInt16();
                return machine == 0x014c; // IMAGE_FILE_MACHINE_I386 (x86)
            }
        }
        catch { return false; }
    }

    // Automatic 32-bit (x86) out-of-process ANT+ Bridge for 64-bit Streamer.bot
    public class AntX86BridgeTransport : IAntPlusTransport
    {
        private const string BridgeExeName = "sbot_heartrate_ant_bridge_v1.exe";
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logWarn;
        private readonly object _lock = new object();
        private readonly AutoResetEvent _initWait = new AutoResetEvent(false);
        private Process _proc;
        private Thread _readThread;
        private bool _initOk;
        private string _initErr = "";

        public bool IsInitialized { get; private set; }
        public string StatusText { get; private set; }
        public event EventHandler<AntBroadcastEventArgs> BroadcastReceived;
        public event EventHandler<string> TransportError;

        public AntX86BridgeTransport(Action<string> logInfo, Action<string> logWarn)
        {
            _logInfo = logInfo ?? delegate { };
            _logWarn = logWarn ?? delegate { };
            StatusText = "x86-Bridge nicht initialisiert";
        }

        private string EnsureBridgeExe(string libDir, out string error)
        {
            error = null;
            string targetDir = !string.IsNullOrEmpty(libDir) && Directory.Exists(libDir) ? libDir : AppDomain.CurrentDomain.BaseDirectory;
            string exePath = Path.Combine(targetDir, BridgeExeName);
            string cfgPath = exePath + ".config";
            if (!File.Exists(cfgPath))
            {
                try
                {
                    File.WriteAllText(cfgPath, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<configuration>\r\n  <runtime>\r\n    <loadFromRemoteSources enabled=\"true\"/>\r\n  </runtime>\r\n</configuration>\r\n", Encoding.UTF8);
                }
                catch { }
            }
            if (File.Exists(exePath)) return exePath;

            string cscPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework\v4.0.30319\csc.exe");
            if (!File.Exists(cscPath))
            {
                error = "Windows .NET Framework x86 Compiler (csc.exe) nicht gefunden.";
                return null;
            }

            string srcPath = Path.Combine(Path.GetTempPath(), "sbot_heartrate_ant_bridge_v1.cs");
            try
            {
                File.WriteAllText(srcPath, GetBridgeSourceCode(), Encoding.UTF8);
                var psi = new ProcessStartInfo
                {
                    FileName = cscPath,
                    Arguments = "/nologo /target:exe /platform:x86 /optimize+ /out:\"" + exePath + "\" \"" + srcPath + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    if (p.ExitCode != 0 || !File.Exists(exePath))
                    {
                        error = "x86-Bridge Kompilierung fehlgeschlagen: " + (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
                        return null;
                    }
                }
                _logInfo("32-bit ANT+ Bridge erfolgreich erstellt: " + exePath);
                return exePath;
            }
            catch (Exception ex)
            {
                error = "x86-Bridge Build-Fehler: " + ex.Message;
                return null;
            }
            finally
            {
                try { if (File.Exists(srcPath)) File.Delete(srcPath); } catch { }
            }
        }

        public bool Initialize(byte usbDeviceNumber, uint baudRate, byte[] networkKey, string libDir)
        {
            lock (_lock)
            {
                DisposeInternal();
                if (networkKey == null || networkKey.Length != 8)
                {
                    StatusText = "ANT+ Network Key fehlt (siehe GUI → Sensoren & ANT+)";
                    OnError(StatusText);
                    return false;
                }

                string exePath = EnsureBridgeExe(libDir, out string buildErr);
                if (string.IsNullOrEmpty(exePath))
                {
                    StatusText = buildErr ?? "x86-Bridge konnte nicht erstellt werden.";
                    OnError(StatusText);
                    return false;
                }

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory,
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    _proc = Process.Start(psi);
                    _initOk = false;
                    _initErr = "";
                    _initWait.Reset();

                    _readThread = new Thread(ReadLoop) { IsBackground = true, Name = "sbot_heartrate_x86_bridge" };
                    _readThread.Start(_proc);

                    string keyHex = BitConverter.ToString(networkKey).Replace("-", "");
                    SendCommandLocked("INIT " + usbDeviceNumber + " " + baudRate + " " + keyHex + " " + (libDir ?? ""));

                    if (!_initWait.WaitOne(8000))
                    {
                        DisposeInternal();
                        StatusText = "Timeout beim Initialisieren der 32-bit ANT+ Bridge (USB-Stick angeschlossen?).";
                        OnError(StatusText);
                        return false;
                    }

                    if (!_initOk)
                    {
                        string err = string.IsNullOrEmpty(_initErr) ? "USB-Stick konnte nicht geöffnet werden." : _initErr;
                        DisposeInternal();
                        StatusText = err;
                        OnError(err);
                        return false;
                    }

                    IsInitialized = true;
                    StatusText = "Aktiv (x86-Bridge • USB #" + usbDeviceNumber + ")";
                    _logInfo("ANT+ USB-Stick #" + usbDeviceNumber + " über 32-bit Bridge initialisiert.");
                    return true;
                }
                catch (Exception ex)
                {
                    DisposeInternal();
                    StatusText = "x86-Bridge Startfehler: " + ex.Message;
                    OnError(StatusText);
                    return false;
                }
            }
        }

        public bool OpenHrmChannel(int channelNumber, ushort deviceNumber, byte deviceType, byte transmissionType, byte rfFrequency, ushort channelPeriod)
        {
            lock (_lock)
            {
                if (!IsInitialized || _proc == null || _proc.HasExited) return false;
                return SendCommandLocked("OPEN " + channelNumber + " " + deviceNumber + " " + deviceType + " " + transmissionType + " " + rfFrequency + " " + channelPeriod);
            }
        }

        public void CloseChannel(int channelNumber)
        {
            lock (_lock)
            {
                if (_proc != null && !_proc.HasExited)
                    SendCommandLocked("CLOSE " + channelNumber);
            }
        }

        private bool SendCommandLocked(string cmd)
        {
            try
            {
                if (_proc == null || _proc.HasExited) return false;
                _proc.StandardInput.WriteLine(cmd);
                _proc.StandardInput.Flush();
                return true;
            }
            catch { return false; }
        }

        private void ReadLoop(object state)
        {
            var proc = state as Process;
            if (proc == null) return;
            try
            {
                string line;
                while ((line = proc.StandardOutput.ReadLine()) != null)
                {
                    if (line.StartsWith("OK INIT", StringComparison.Ordinal))
                    {
                        _initOk = true;
                        _initWait.Set();
                    }
                    else if (line.StartsWith("ERR INIT ", StringComparison.Ordinal))
                    {
                        _initOk = false;
                        _initErr = line.Substring(9);
                        _initWait.Set();
                    }
                    else if (line.StartsWith("DATA ", StringComparison.Ordinal))
                    {
                        string[] parts = line.Split(' ');
                        if (parts.Length >= 4 &&
                            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ch) &&
                            ushort.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort devId))
                        {
                            byte[] payload = ParseHexBytes(parts[3]);
                            if (payload != null && payload.Length >= 8)
                            {
                                EventHandler<AntBroadcastEventArgs> h = BroadcastReceived;
                                if (h != null)
                                {
                                    h(this, new AntBroadcastEventArgs
                                    {
                                        ChannelNumber = ch,
                                        DeviceNumber = devId,
                                        TransmissionType = 0,
                                        Payload = payload
                                    });
                                }
                            }
                        }
                    }
                    else if (line.StartsWith("LOG ", StringComparison.Ordinal))
                        _logInfo("[x86-Bridge] " + line.Substring(4));
                    else if (line.StartsWith("WARN ", StringComparison.Ordinal))
                        _logWarn("[x86-Bridge] " + line.Substring(5));
                }
            }
            catch { }
            finally
            {
                _initWait.Set();
            }
        }

        private static byte[] ParseHexBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex) || (hex.Length % 2) != 0) return null;
            byte[] res = new byte[hex.Length / 2];
            for (int i = 0; i < res.Length; i++)
            {
                if (!byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out res[i]))
                    return null;
            }
            return res;
        }

        private void OnError(string msg)
        {
            EventHandler<string> h = TransportError;
            if (h != null) h(this, msg);
        }

        private void DisposeInternal()
        {
            IsInitialized = false;
            if (_proc != null)
            {
                try { if (!_proc.HasExited) { _proc.StandardInput.WriteLine("QUIT"); _proc.StandardInput.Flush(); _proc.WaitForExit(300); } } catch { }
                try { if (!_proc.HasExited) _proc.Kill(); } catch { }
                try { _proc.Dispose(); } catch { }
                _proc = null;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                DisposeInternal();
                StatusText = "x86-Bridge gestoppt";
            }
        }

        private static string GetBridgeSourceCode()
        {
            return @"using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport(""kernel32.dll"", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    private static object _device;
    private static Assembly _asm;
    private static readonly Dictionary<int, object> _channels = new Dictionary<int, object>();
    private static readonly Dictionary<int, ushort> _hints = new Dictionary<int, ushort>();

    private static void Main()
    {
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line == ""QUIT"") break;
            if (line.StartsWith(""INIT "", StringComparison.Ordinal))
                HandleInit(line.Substring(5));
            else if (line.StartsWith(""OPEN "", StringComparison.Ordinal))
                HandleOpen(line.Substring(5));
            else if (line.StartsWith(""CLOSE "", StringComparison.Ordinal))
                HandleClose(line.Substring(6));
        }
        DisposeDevice();
    }

    private static void HandleInit(string args)
    {
        try
        {
            DisposeDevice();
            string[] p = args.Split(new char[] { ' ' }, 4);
            byte usbIdx = byte.Parse(p[0], CultureInfo.InvariantCulture);
            uint baud = uint.Parse(p[1], CultureInfo.InvariantCulture);
            byte[] key = ParseHex(p[2]);
            string libDir = p.Length >= 4 ? p[3].Trim() : AppDomain.CurrentDomain.BaseDirectory;
            if (string.IsNullOrEmpty(libDir) || !Directory.Exists(libDir)) libDir = AppDomain.CurrentDomain.BaseDirectory;

            SetDllDirectory(libDir);
            string dllPath = File.Exists(Path.Combine(libDir, ""ANT_NET.dll""))
                ? Path.Combine(libDir, ""ANT_NET.dll"")
                : Path.Combine(libDir, ""ANT_Managed_Library.dll"");
            if (!File.Exists(dllPath))
            {
                Console.WriteLine(""ERR INIT ANT_NET.dll / ANT_Managed_Library.dll nicht gefunden in "" + libDir);
                Console.Out.Flush();
                return;
            }
            _asm = Assembly.LoadFrom(dllPath);
            Type devType = _asm.GetType(""ANT_Managed_Library.ANT_Device"");
            _device = Activator.CreateInstance(devType, new object[] { usbIdx, baud });
            Invoke(_device, ""ResetSystem"", new object[] { (uint)500 });
            Invoke(_device, ""setNetworkKey"", new object[] { (byte)0, key, (uint)500 });
            TryInvoke(_device, ""enableRxExtendedMessages"", new object[] { true, (uint)500 });
            Console.WriteLine(""OK INIT"");
            Console.Out.Flush();
        }
        catch (Exception ex)
        {
            string msg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
            Console.WriteLine(""ERR INIT USB-Fehler: "" + msg.Replace('\r', ' ').Replace('\n', ' '));
            Console.Out.Flush();
        }
    }

    private static void HandleOpen(string args)
    {
        try
        {
            string[] p = args.Split(' ');
            int chNum = int.Parse(p[0], CultureInfo.InvariantCulture);
            ushort devNum = ushort.Parse(p[1], CultureInfo.InvariantCulture);
            byte devType = byte.Parse(p[2], CultureInfo.InvariantCulture);
            byte txType = byte.Parse(p[3], CultureInfo.InvariantCulture);
            byte rfFreq = byte.Parse(p[4], CultureInfo.InvariantCulture);
            ushort period = ushort.Parse(p[5], CultureInfo.InvariantCulture);

            object ch = Invoke(_device, ""getChannel"", new object[] { chNum });
            if (ch == null) { Console.WriteLine(""WARN Kanal #"" + chNum + "" nicht verfügbar.""); Console.Out.Flush(); return; }
            _channels[chNum] = ch;
            _hints[chNum] = devNum;

            EventInfo ev = ch.GetType().GetEvent(""channelResponse"");
            if (ev != null)
            {
                var relay = new ChannelRelay(chNum);
                Delegate del = Delegate.CreateDelegate(ev.EventHandlerType, relay, typeof(ChannelRelay).GetMethod(""OnResp""));
                ev.AddEventHandler(ch, del);
            }

            Type ctEnum = _asm.GetType(""ANT_Managed_Library.ANT_ReferenceLibrary+ChannelType"");
            object slaveEnum = ctEnum != null ? Enum.ToObject(ctEnum, (byte)0x00) : (object)(byte)0x00;
            Invoke(ch, ""assignChannel"", new object[] { slaveEnum, (byte)0, (uint)500 });
            Invoke(ch, ""setChannelID"", new object[] { devNum, false, devType, txType, (uint)500 });
            Invoke(ch, ""setChannelFreq"", new object[] { rfFreq, (uint)500 });
            Invoke(ch, ""setChannelPeriod"", new object[] { period, (uint)500 });
            Invoke(ch, ""openChannel"", new object[] { (uint)500 });
            Console.WriteLine(""OK OPEN "" + chNum);
            Console.Out.Flush();
        }
        catch (Exception ex)
        {
            string msg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
            Console.WriteLine(""WARN Kanal-Fehler: "" + msg.Replace('\r', ' ').Replace('\n', ' '));
            Console.Out.Flush();
        }
    }

    private static void HandleClose(string args)
    {
        try
        {
            int chNum = int.Parse(args.Trim(), CultureInfo.InvariantCulture);
            object ch;
            if (_channels.TryGetValue(chNum, out ch))
            {
                TryInvoke(ch, ""closeChannel"", new object[] { (uint)500 });
                TryInvoke(ch, ""unassignChannel"", new object[] { (uint)500 });
                _channels.Remove(chNum);
            }
            _hints.Remove(chNum);
        }
        catch { }
    }

    private static void DisposeDevice()
    {
        foreach (var kv in _channels)
        {
            TryInvoke(kv.Value, ""closeChannel"", new object[] { (uint)200 });
            TryInvoke(kv.Value, ""unassignChannel"", new object[] { (uint)200 });
        }
        _channels.Clear();
        _hints.Clear();
        IDisposable d = _device as IDisposable;
        if (d != null) { try { d.Dispose(); } catch { } }
        _device = null;
    }

    private static byte[] ParseHex(string hex)
    {
        byte[] b = new byte[hex.Length / 2];
        for (int i = 0; i < b.Length; i++) b[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return b;
    }

    private static object Invoke(object target, string name, object[] args)
    {
        foreach (MethodInfo m in target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (m.Name != name) continue;
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length != args.Length) continue;
            bool ok = true;
            for (int i = 0; i < ps.Length; i++)
            {
                if (args[i] != null && !ps[i].ParameterType.IsAssignableFrom(args[i].GetType())) { ok = false; break; }
            }
            if (ok) return m.Invoke(target, args);
        }
        throw new MissingMethodException(target.GetType().Name, name);
    }

    private static void TryInvoke(object target, string name, object[] args) { try { Invoke(target, name, args); } catch { } }

    public class ChannelRelay
    {
        private readonly int _ch;
        public ChannelRelay(int ch) { _ch = ch; }
        public void OnResp(object response)
        {
            try
            {
                if (response == null) return;
                Type rt = response.GetType();
                FieldInfo rf = rt.GetField(""responseID"");
                if (rf == null) return;
                byte respId = Convert.ToByte(rf.GetValue(response), CultureInfo.InvariantCulture);
                if (respId != 0x4E && respId != 0x4F) return;

                FieldInfo mf = rt.GetField(""messageContents"");
                byte[] contents = mf != null ? mf.GetValue(response) as byte[] : null;
                if (contents == null || contents.Length < 9) return;
                byte[] payload = new byte[8];
                Array.Copy(contents, 1, payload, 0, 8);

                ushort devId = _hints.ContainsKey(_ch) ? _hints[_ch] : (ushort)0;
                MethodInfo getExt = rt.GetMethod(""getDeviceIDfromExt"");
                if (getExt != null)
                {
                    try
                    {
                        object cid = getExt.Invoke(response, null);
                        if (cid != null)
                        {
                            FieldInfo df = cid.GetType().GetField(""deviceNumber"");
                            if (df != null) devId = Convert.ToUInt16(df.GetValue(cid), CultureInfo.InvariantCulture);
                        }
                    }
                    catch { }
                }
                if (devId == 0 && _channels.ContainsKey(_ch))
                {
                    try
                    {
                        object cid = Invoke(_channels[_ch], ""requestID"", new object[] { (uint)250 });
                        if (cid != null)
                        {
                            FieldInfo df = cid.GetType().GetField(""deviceNumber"");
                            if (df != null) devId = Convert.ToUInt16(df.GetValue(cid), CultureInfo.InvariantCulture);
                        }
                    }
                    catch { }
                }
                Console.WriteLine(""DATA "" + _ch + "" "" + devId + "" "" + BitConverter.ToString(payload).Replace(""-"", """"));
                Console.Out.Flush();
            }
            catch { }
        }
    }
}
";
        }
    }

    // Multi-channel ANT+ HRM Manager (event-driven, watchdog timeout, reconnect, scan)
    public class AntPlusHrmManager : IDisposable
    {
        private readonly IAntPlusTransport _transport;
        private readonly Action<HeartRateSample> _onSample;
        private readonly Action<ushort, int> _onScanDiscovered;
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logWarn;
        private readonly object _lock = new object();

        private PluginSettings _settings;
        private byte[] _networkKey;
        private string _libDir;
        private Timer _watchdogTimer;
        private Timer _reconnectTimer;
        private bool _isRunning;
        private bool _isScanning;
        private int _scanChannel = -1;
        private bool _disposed;

        private readonly Dictionary<ushort, SensorRuntimeState> _sensors = new Dictionary<ushort, SensorRuntimeState>();
        private readonly Dictionary<int, ushort> _channelToDevice = new Dictionary<int, ushort>();
        private readonly HashSet<ushort> _manuallyDisconnectedIds = new HashSet<ushort>();

        public bool IsRunning { get { lock (_lock) { return _isRunning; } } }
        public bool IsScanning { get { lock (_lock) { return _isScanning; } } }
        public string TransportStatus { get { return _transport != null ? _transport.StatusText : "Kein Transport"; } }

        public AntPlusHrmManager(
            IAntPlusTransport transport,
            Action<HeartRateSample> onSample,
            Action<ushort, int> onScanDiscovered,
            Action<string> logInfo,
            Action<string> logWarn)
        {
            _transport = transport;
            _onSample = onSample ?? delegate { };
            _onScanDiscovered = onScanDiscovered ?? delegate { };
            _logInfo = logInfo ?? delegate { };
            _logWarn = logWarn ?? delegate { };
            if (_transport != null)
            {
                _transport.BroadcastReceived += HandleBroadcast;
                _transport.TransportError += HandleTransportError;
            }
        }

        public bool Start(PluginSettings settings, byte[] networkKey, string libDir)
        {
            lock (_lock)
            {
                if (_disposed) return false;
                _settings = settings.Clone();
                _networkKey = networkKey;
                _libDir = libDir;

                bool ok = _transport.Initialize(_settings.UsbDeviceNumber, _settings.BaudRate, _networkKey, _libDir);
                if (!ok)
                {
                    if (_settings.AutoReconnect)
                        ScheduleReconnectLocked();
                    return false;
                }

                _isRunning = true;
                SyncSavedSensorsLocked();

                if (_watchdogTimer == null)
                    _watchdogTimer = new Timer(WatchdogTick, null, 2000, 2000);
                return true;
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                _isRunning = false;
                _isScanning = false;
                _scanChannel = -1;
                if (_watchdogTimer != null) { _watchdogTimer.Dispose(); _watchdogTimer = null; }
                if (_reconnectTimer != null) { _reconnectTimer.Dispose(); _reconnectTimer = null; }
                _channelToDevice.Clear();
                foreach (var st in _sensors.Values)
                {
                    if (st.Connected)
                    {
                        st.Connected = false;
                        EmitSample(st, st.LastBpm, false, DateTime.UtcNow);
                    }
                    st.ChannelNumber = -1;
                }
                if (_transport != null) _transport.Dispose();
            }
        }

        public bool ConnectSensor(ushort deviceNumber)
        {
            lock (_lock)
            {
                if (!_isRunning || _transport == null || !_transport.IsInitialized)
                    return false;
                _manuallyDisconnectedIds.Remove(deviceNumber);
                if (_sensors.TryGetValue(deviceNumber, out SensorRuntimeState st))
                {
                    st.ManuallyDisconnected = false;
                    if (st.ChannelNumber >= 0) return true;
                    int ch = FindFreeChannelLocked();
                    if (ch < 0) return false;
                    byte trans = FindTransmissionTypeLocked(deviceNumber);
                    if (_transport.OpenHrmChannel(ch, deviceNumber, _settings.DeviceType, trans, _settings.RfFrequency, _settings.ChannelPeriod))
                    {
                        st.ChannelNumber = ch;
                        _channelToDevice[ch] = deviceNumber;
                        return true;
                    }
                }
                return false;
            }
        }

        public void DisconnectSensor(ushort deviceNumber)
        {
            lock (_lock)
            {
                _manuallyDisconnectedIds.Add(deviceNumber);
                if (_sensors.TryGetValue(deviceNumber, out SensorRuntimeState st))
                {
                    st.ManuallyDisconnected = true;
                    if (st.ChannelNumber >= 0)
                    {
                        int ch = st.ChannelNumber;
                        if (_transport != null) _transport.CloseChannel(ch);
                        _channelToDevice.Remove(ch);
                        st.ChannelNumber = -1;
                    }
                    if (st.Connected)
                    {
                        st.Connected = false;
                        EmitSample(st, st.LastBpm, false, DateTime.UtcNow);
                    }
                }
            }
        }

        public void UpsertSensor(ushort oldDeviceNumber, SensorProfile updated, bool connectIfAuto)
        {
            if (updated == null) return;
            lock (_lock)
            {
                bool wasManuallyDisconnected = _manuallyDisconnectedIds.Contains(oldDeviceNumber);
                if (_sensors.TryGetValue(oldDeviceNumber, out SensorRuntimeState oldSt))
                {
                    if (oldSt.ManuallyDisconnected) wasManuallyDisconnected = true;
                    if (oldSt.ChannelNumber >= 0)
                    {
                        int ch = oldSt.ChannelNumber;
                        if (_transport != null) _transport.CloseChannel(ch);
                        _channelToDevice.Remove(ch);
                        oldSt.ChannelNumber = -1;
                    }
                    if (oldSt.Connected)
                    {
                        oldSt.Connected = false;
                        EmitSample(oldSt, oldSt.LastBpm, false, DateTime.UtcNow);
                    }
                    _sensors.Remove(oldDeviceNumber);
                }
                _manuallyDisconnectedIds.Remove(oldDeviceNumber);

                if (_settings != null && _settings.SavedSensors != null)
                {
                    bool replaced = false;
                    for (int i = 0; i < _settings.SavedSensors.Count; i++)
                    {
                        if (_settings.SavedSensors[i].DeviceNumber == oldDeviceNumber)
                        {
                            _settings.SavedSensors[i] = updated.Clone();
                            replaced = true;
                            break;
                        }
                    }
                    if (!replaced)
                        _settings.SavedSensors.Add(updated.Clone());
                }

                if (wasManuallyDisconnected)
                    _manuallyDisconnectedIds.Add(updated.DeviceNumber);

                var st = new SensorRuntimeState
                {
                    DeviceNumber = updated.DeviceNumber,
                    Name = updated.Name,
                    Slug = updated.Slug,
                    IsPrimary = updated.IsPrimary,
                    ChannelNumber = -1,
                    ManuallyDisconnected = wasManuallyDisconnected || !updated.AutoConnect
                };
                _sensors[updated.DeviceNumber] = st;

                if (_isRunning && _transport != null && _transport.IsInitialized && connectIfAuto && updated.AutoConnect && !wasManuallyDisconnected)
                {
                    int ch = FindFreeChannelLocked();
                    if (ch >= 0 && _transport.OpenHrmChannel(ch, updated.DeviceNumber, _settings.DeviceType, updated.TransmissionType, _settings.RfFrequency, _settings.ChannelPeriod))
                    {
                        st.ChannelNumber = ch;
                        _channelToDevice[ch] = updated.DeviceNumber;
                    }
                }
            }
        }

        public void RemoveSensor(ushort deviceNumber)
        {
            lock (_lock)
            {
                _manuallyDisconnectedIds.Remove(deviceNumber);
                if (_sensors.TryGetValue(deviceNumber, out SensorRuntimeState st))
                {
                    if (st.ChannelNumber >= 0)
                    {
                        int ch = st.ChannelNumber;
                        if (_transport != null) _transport.CloseChannel(ch);
                        _channelToDevice.Remove(ch);
                        st.ChannelNumber = -1;
                    }
                    if (st.Connected)
                    {
                        st.Connected = false;
                        EmitSample(st, st.LastBpm, false, DateTime.UtcNow);
                    }
                    _sensors.Remove(deviceNumber);
                }
                if (_settings != null && _settings.SavedSensors != null)
                    _settings.SavedSensors.RemoveAll(p => p != null && p.DeviceNumber == deviceNumber);
            }
        }

        public bool StartScan()
        {
            lock (_lock)
            {
                if (!_isRunning || _transport == null || !_transport.IsInitialized)
                    return false;
                if (_isScanning) return true;
                int ch = FindFreeChannelLocked();
                if (ch < 0) return false;
                if (_transport.OpenHrmChannel(ch, 0, _settings.DeviceType, 0, _settings.RfFrequency, _settings.ChannelPeriod))
                {
                    _scanChannel = ch;
                    _isScanning = true;
                    _logInfo("ANT+ Wildcard-Scan auf Kanal #" + ch + " gestartet.");
                    return true;
                }
                return false;
            }
        }

        public void StopScan()
        {
            lock (_lock)
            {
                if (!_isScanning) return;
                if (_scanChannel >= 0 && _transport != null)
                    _transport.CloseChannel(_scanChannel);
                _scanChannel = -1;
                _isScanning = false;
            }
        }

        public List<SensorRuntimeState> GetSensorSnapshots()
        {
            lock (_lock)
            {
                var list = new List<SensorRuntimeState>();
                foreach (var st in _sensors.Values)
                {
                    list.Add(new SensorRuntimeState
                    {
                        DeviceNumber = st.DeviceNumber,
                        Name = st.Name,
                        Slug = st.Slug,
                        IsPrimary = st.IsPrimary,
                        ChannelNumber = st.ChannelNumber,
                        LastBpm = st.LastBpm,
                        Connected = st.Connected,
                        ManuallyDisconnected = st.ManuallyDisconnected,
                        LastZone = st.LastZone,
                        LastPacketUtc = st.LastPacketUtc
                    });
                }
                return list;
            }
        }

        private void SyncSavedSensorsLocked()
        {
            _sensors.Clear();
            _channelToDevice.Clear();
            if (_settings == null || _settings.SavedSensors == null) return;
            for (int i = 0; i < _settings.SavedSensors.Count && i < MaxAntChannels; i++)
            {
                SensorProfile p = _settings.SavedSensors[i];
                if (p == null) continue;
                bool isManuallyDisc = _manuallyDisconnectedIds.Contains(p.DeviceNumber);
                var st = new SensorRuntimeState
                {
                    DeviceNumber = p.DeviceNumber,
                    Name = p.Name,
                    Slug = p.Slug,
                    IsPrimary = p.IsPrimary,
                    ChannelNumber = -1,
                    ManuallyDisconnected = isManuallyDisc || !p.AutoConnect
                };
                _sensors[p.DeviceNumber] = st;
                if (p.AutoConnect && !isManuallyDisc)
                {
                    int ch = FindFreeChannelLocked();
                    if (ch >= 0 && _transport.OpenHrmChannel(ch, p.DeviceNumber, _settings.DeviceType, p.TransmissionType, _settings.RfFrequency, _settings.ChannelPeriod))
                    {
                        st.ChannelNumber = ch;
                        _channelToDevice[ch] = p.DeviceNumber;
                    }
                }
            }
        }

        private int FindFreeChannelLocked()
        {
            for (int ch = 0; ch < MaxAntChannels; ch++)
            {
                if (ch == _scanChannel) continue;
                if (!_channelToDevice.ContainsKey(ch))
                    return ch;
            }
            return -1;
        }

        private byte FindTransmissionTypeLocked(ushort deviceNumber)
        {
            if (_settings != null && _settings.SavedSensors != null)
            {
                for (int i = 0; i < _settings.SavedSensors.Count; i++)
                {
                    if (_settings.SavedSensors[i].DeviceNumber == deviceNumber)
                        return _settings.SavedSensors[i].TransmissionType;
                }
            }
            return 0;
        }

        private void HandleBroadcast(object sender, AntBroadcastEventArgs e)
        {
            if (e == null || !TryParseAntHrmBroadcast(e.Payload, out int bpm))
                return;

            DateTime now = DateTime.UtcNow;
            SensorRuntimeState target = null;
            bool isScanHit = false;
            ushort discoveredId = e.DeviceNumber;

            lock (_lock)
            {
                if (_isScanning && e.ChannelNumber == _scanChannel)
                {
                    isScanHit = true;
                }
                else if (_channelToDevice.TryGetValue(e.ChannelNumber, out ushort mappedDev) &&
                         _sensors.TryGetValue(mappedDev, out SensorRuntimeState st))
                {
                    if (st.ManuallyDisconnected)
                        return;
                    st.LastBpm = bpm;
                    st.Connected = true;
                    st.LastPacketUtc = now;
                    target = st;
                }
            }

            if (isScanHit)
            {
                _onScanDiscovered(discoveredId, bpm);
                return;
            }

            if (target != null)
                EmitSample(target, bpm, true, now);
        }

        private void WatchdogTick(object state)
        {
            List<SensorRuntimeState> timedOut = null;
            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                if (!_isRunning || _settings == null) return;
                int timeoutMs = Math.Max(3000, _settings.SignalTimeoutMs);
                foreach (var st in _sensors.Values)
                {
                    if (st.Connected && (now - st.LastPacketUtc).TotalMilliseconds > timeoutMs)
                    {
                        st.Connected = false;
                        if (timedOut == null) timedOut = new List<SensorRuntimeState>();
                        timedOut.Add(st);
                    }
                }
            }
            if (timedOut != null)
            {
                for (int i = 0; i < timedOut.Count; i++)
                    EmitSample(timedOut[i], timedOut[i].LastBpm, false, now);
            }
        }

        private void HandleTransportError(object sender, string msg)
        {
            _logWarn("ANT+ Transport: " + msg);
            lock (_lock)
            {
                if (_settings != null && _settings.AutoReconnect && !_disposed)
                    ScheduleReconnectLocked();
            }
        }

        private void ScheduleReconnectLocked()
        {
            if (_reconnectTimer != null) return;
            int delay = _settings != null ? Math.Max(2000, _settings.ReconnectDelayMs) : 5000;
            _reconnectTimer = new Timer(delegate
            {
                lock (_lock)
                {
                    if (_reconnectTimer != null) { _reconnectTimer.Dispose(); _reconnectTimer = null; }
                    if (_disposed || _settings == null) return;
                }
                Start(_settings, _networkKey, _libDir);
            }, null, delay, Timeout.Infinite);
        }

        private void EmitSample(SensorRuntimeState st, int bpm, bool connected, DateTime utcNow)
        {
            _onSample(new HeartRateSample
            {
                DeviceNumber = st.DeviceNumber,
                SensorName = st.Name,
                SensorSlug = st.Slug,
                IsPrimary = st.IsPrimary,
                Bpm = bpm,
                Connected = connected,
                TimestampUtc = utcNow
            });
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
            }
            Stop();
        }
    }

    // =========================================================================
    // 2b. WINDOWS NATIVE BLUETOOTH LE (BLE GATT 0x180D / 0x2A37) MONITOR
    // =========================================================================
    public static bool TryParseBleHeartRateMeasurement(byte[] data, out int bpm)
    {
        bpm = 0;
        if (data == null || data.Length < 2) return false;
        bool is16Bit = (data[0] & 0x01) != 0;
        if (is16Bit)
        {
            if (data.Length < 3) return false;
            bpm = data[1] | (data[2] << 8);
        }
        else
        {
            bpm = data[1];
        }
        return bpm > 0 && bpm <= 255;
    }

    public class BleHeartRateMonitor : IDisposable
    {
        private static readonly Guid GuidHeartRateService = new Guid("0000180D-0000-1000-8000-00805F9B34FB");
        private const ushort UuidHeartRateMeasurement = 0x2A37;
        private const ushort UuidCccd = 0x2902;

        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint BLUETOOTH_GATT_FLAG_NONE = 0x00000000;
        private const int CharacteristicValueChangedEvent = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BTH_LE_UUID
        {
            public int IsShortUuid;
            public Guid LongUuid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BTH_LE_GATT_SERVICE
        {
            public BTH_LE_UUID ServiceUuid;
            public ushort AttributeHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BTH_LE_GATT_CHARACTERISTIC
        {
            public ushort ServiceHandle;
            public BTH_LE_UUID CharacteristicUuid;
            public ushort AttributeHandle;
            public ushort CharacteristicValueHandle;
            [MarshalAs(UnmanagedType.U1)] public bool IsBroadcastable;
            [MarshalAs(UnmanagedType.U1)] public bool IsReadable;
            [MarshalAs(UnmanagedType.U1)] public bool IsWritable;
            [MarshalAs(UnmanagedType.U1)] public bool IsWritableWithoutResponse;
            [MarshalAs(UnmanagedType.U1)] public bool IsSignedWritable;
            [MarshalAs(UnmanagedType.U1)] public bool IsNotifiable;
            [MarshalAs(UnmanagedType.U1)] public bool IsIndicatable;
            [MarshalAs(UnmanagedType.U1)] public bool HasExtendedProperties;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BTH_LE_GATT_DESCRIPTOR
        {
            public ushort ServiceHandle;
            public ushort CharacteristicHandle;
            public int DescriptorType;
            public BTH_LE_UUID DescriptorUuid;
            public ushort AttributeHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BTH_LE_GATT_DESCRIPTOR_VALUE_CCCD
        {
            public int DescriptorType;
            public BTH_LE_UUID DescriptorUuid;
            [MarshalAs(UnmanagedType.U1)] public bool IsSubscribeToNotification;
            [MarshalAs(UnmanagedType.U1)] public bool IsSubscribeToIndication;
            public uint DataSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_GATT_VALUE_CHANGED_EVENT_REGISTRATION
        {
            public ushort NumCharacteristics;
            public BTH_LE_GATT_CHARACTERISTIC Characteristic;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void GattEventCallback(int eventType, IntPtr eventOutParameter, IntPtr context);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        private const uint SPDRP_DEVICEDESC = 0x00000000;
        private const uint SPDRP_FRIENDLYNAME = 0x0000000C;

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, uint property, out uint propertyRegDataType, IntPtr propertyBuffer, uint propertyBufferSize, out uint requiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, ref SP_DEVINFO_DATA deviceInfoData);

        public class BleDeviceInfo
        {
            public ushort DeviceId { get; set; }
            public string Name { get; set; }
            public string Path { get; set; }
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern int BluetoothGATTGetServices(IntPtr hDevice, ushort servicesBufferCount, [Out] BTH_LE_GATT_SERVICE[] servicesBuffer, out ushort servicesBufferActual, uint flags);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern int BluetoothGATTGetCharacteristics(IntPtr hDevice, ref BTH_LE_GATT_SERVICE service, ushort characteristicsBufferCount, [Out] BTH_LE_GATT_CHARACTERISTIC[] characteristicsBuffer, out ushort characteristicsBufferActual, uint flags);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern int BluetoothGATTGetDescriptors(IntPtr hDevice, ref BTH_LE_GATT_CHARACTERISTIC characteristic, ushort descriptorsBufferCount, [Out] BTH_LE_GATT_DESCRIPTOR[] descriptorsBuffer, out ushort descriptorsBufferActual, uint flags);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern int BluetoothGATTSetDescriptorValue(IntPtr hDevice, ref BTH_LE_GATT_DESCRIPTOR descriptor, ref BTH_LE_GATT_DESCRIPTOR_VALUE_CCCD descriptorValue, uint flags);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern int BluetoothGATTRegisterEvent(IntPtr hService, int eventType, ref BLUETOOTH_GATT_VALUE_CHANGED_EVENT_REGISTRATION eventParameterIn, GattEventCallback callback, IntPtr callbackContext, out IntPtr pEventHandle, uint flags);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern int BluetoothGATTUnregisterEvent(IntPtr eventHandle, uint flags);

        private readonly object _lock = new object();
        private readonly Action<HeartRateSample> _onSample;
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logWarn;
        private IntPtr _deviceHandle = IntPtr.Zero;
        private IntPtr _eventHandle = IntPtr.Zero;
        private GattEventCallback _pinnedCallback;
        private bool _isRunning;
        private bool _manuallyDisconnected;
        private ushort _deviceId;
        private string _sensorName = "BLE Herzfrequenz";
        private string _sensorSlug = "primary";
        private bool _isPrimary = true;
        private int _lastBpm;

        public bool IsRunning { get { lock (_lock) { return _isRunning; } } }
        public bool IsConnected { get { lock (_lock) { return _deviceHandle != IntPtr.Zero && !_manuallyDisconnected; } } }
        public ushort ConnectedDeviceId { get { lock (_lock) { return _deviceId; } } }
        public string StatusText { get; private set; }

        public BleHeartRateMonitor(Action<HeartRateSample> onSample, Action<string> logInfo, Action<string> logWarn)
        {
            _onSample = onSample ?? delegate { };
            _logInfo = logInfo ?? delegate { };
            _logWarn = logWarn ?? delegate { };
            StatusText = "BLE nicht gestartet";
        }

        public static List<BleDeviceInfo> EnumerateHeartRateDevices()
        {
            var result = new List<BleDeviceInfo>();
            Guid hrGuid = GuidHeartRateService;
            IntPtr hDevInfo = SetupDiGetClassDevs(ref hrGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
                return result;
            try
            {
                uint index = 0;
                while (true)
                {
                    var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                    if (!SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref hrGuid, index++, ref ifData))
                        break;
                    var devInfo = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                    SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, IntPtr.Zero, 0, out uint reqSize, ref devInfo);
                    if (reqSize == 0) continue;
                    IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(hDevInfo, ref ifData, detailBuf, reqSize, out uint _, ref devInfo))
                        {
                            string path = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                            if (!string.IsNullOrEmpty(path))
                            {
                                ushort id = ComputeDeviceId(path);
                                string name = ReadDeviceProperty(hDevInfo, ref devInfo, SPDRP_FRIENDLYNAME);
                                if (string.IsNullOrWhiteSpace(name))
                                    name = ReadDeviceProperty(hDevInfo, ref devInfo, SPDRP_DEVICEDESC);
                                if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "Bluetooth LE Generic Attribute Service", StringComparison.OrdinalIgnoreCase))
                                    name = "BLE Herzfrequenz #" + id;
                                result.Add(new BleDeviceInfo { DeviceId = id, Name = name.Trim(), Path = path });
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(detailBuf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(hDevInfo); }
            return result;
        }

        private static string ReadDeviceProperty(IntPtr hDevInfo, ref SP_DEVINFO_DATA devInfo, uint prop)
        {
            try
            {
                SetupDiGetDeviceRegistryProperty(hDevInfo, ref devInfo, prop, out uint _, IntPtr.Zero, 0, out uint reqSize);
                if (reqSize == 0 || reqSize > 4096) return null;
                IntPtr buf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    if (SetupDiGetDeviceRegistryProperty(hDevInfo, ref devInfo, prop, out uint _, buf, reqSize, out uint _))
                        return Marshal.PtrToStringUni(buf);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { }
            return null;
        }

        public static List<string> EnumerateHeartRateDevicePaths()
        {
            var devices = EnumerateHeartRateDevices();
            var result = new List<string>(devices.Count);
            for (int i = 0; i < devices.Count; i++) result.Add(devices[i].Path);
            return result;
        }

        public static ushort ComputeDeviceId(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return 1001;
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < devicePath.Length; i++)
                    hash = hash * 31 + char.ToUpperInvariant(devicePath[i]);
                ushort id = (ushort)(Math.Abs(hash) % 60000 + 1000);
                return id == 0 ? (ushort)1001 : id;
            }
        }

        private static ushort GetShortUuid(BTH_LE_UUID uuid)
        {
            if (uuid.IsShortUuid != 0)
            {
                byte[] b = uuid.LongUuid.ToByteArray();
                return (ushort)(b[0] | (b[1] << 8));
            }
            byte[] bytes = uuid.LongUuid.ToByteArray();
            return (ushort)(bytes[0] | (bytes[1] << 8));
        }

        public bool Start(PluginSettings settings)
        {
            lock (_lock)
            {
                StopInternal();
                _manuallyDisconnected = false;
                if (settings == null || settings.SavedSensors == null || settings.SavedSensors.Count == 0)
                {
                    _isRunning = true;
                    StatusText = "Bereit (keine BLE-Sensoren konfiguriert)";
                    _logInfo("Bluetooth LE Monitor bereit (keine Sensoren gespeichert).");
                    return true;
                }

                SensorProfile target = null;
                for (int i = 0; i < settings.SavedSensors.Count; i++)
                {
                    if (settings.SavedSensors[i] != null && settings.SavedSensors[i].IsPrimary && settings.SavedSensors[i].AutoConnect)
                    {
                        target = settings.SavedSensors[i];
                        break;
                    }
                }
                if (target == null)
                {
                    for (int i = 0; i < settings.SavedSensors.Count; i++)
                    {
                        if (settings.SavedSensors[i] != null && settings.SavedSensors[i].AutoConnect)
                        {
                            target = settings.SavedSensors[i];
                            break;
                        }
                    }
                }
                if (target == null)
                {
                    _isRunning = true;
                    StatusText = "Bereit (kein BLE-Sensor mit Auto-Connect)";
                    return true;
                }
                return ConnectProfileLocked(target);
            }
        }

        public bool ConnectSensor(SensorProfile profile)
        {
            if (profile == null) return false;
            lock (_lock)
            {
                _manuallyDisconnected = false;
                return ConnectProfileLocked(profile);
            }
        }

        public void DisconnectSensor(ushort deviceNumber)
        {
            bool emitDisc = false;
            ushort oldId = 0;
            string oldName = "";
            string oldSlug = "";
            bool oldPrimary = true;
            int oldBpm = 0;
            lock (_lock)
            {
                if (deviceNumber == 0 || _deviceId == deviceNumber || _deviceHandle != IntPtr.Zero)
                {
                    _manuallyDisconnected = true;
                    emitDisc = _deviceHandle != IntPtr.Zero;
                    oldId = _deviceId;
                    oldName = _sensorName;
                    oldSlug = _sensorSlug;
                    oldPrimary = _isPrimary;
                    oldBpm = _lastBpm;
                    StopInternal();
                    _isRunning = true;
                    StatusText = "Manuell getrennt (Bluetooth LE)";
                    _logInfo("Bluetooth LE Sensor manuell getrennt.");
                }
            }
            if (emitDisc)
            {
                _onSample(new HeartRateSample
                {
                    DeviceNumber = oldId,
                    SensorName = oldName,
                    SensorSlug = oldSlug,
                    IsPrimary = oldPrimary,
                    Bpm = oldBpm,
                    Connected = false,
                    TimestampUtc = DateTime.UtcNow
                });
            }
        }

        public void UpdateSensor(ushort oldDeviceNumber, SensorProfile updated)
        {
            if (updated == null) return;
            lock (_lock)
            {
                bool wasActive = _deviceHandle != IntPtr.Zero && (_deviceId == oldDeviceNumber || oldDeviceNumber == 0);
                if (!wasActive) return;
                bool wasManualDisc = _manuallyDisconnected;
                StopInternal();
                if (!wasManualDisc && updated.AutoConnect)
                    ConnectProfileLocked(updated);
                else
                    _isRunning = true;
            }
        }

        private bool ConnectProfileLocked(SensorProfile profile)
        {
            StopInternal();
            _sensorName = string.IsNullOrWhiteSpace(profile.Name) ? "BLE Herzfrequenz" : profile.Name;
            _sensorSlug = string.IsNullOrWhiteSpace(profile.Slug) ? "primary" : profile.Slug;
            _isPrimary = profile.IsPrimary;

            List<BleDeviceInfo> devices = EnumerateHeartRateDevices();
            if (devices.Count == 0)
            {
                _isRunning = true;
                StatusText = "Kein gekoppelter Bluetooth-LE Herzfrequenz-Sensor gefunden. Bitte Brustgurt anlegen und zuerst in Windows-Einstellungen → Bluetooth koppeln.";
                _logWarn(StatusText);
                return false;
            }

            BleDeviceInfo chosen = null;
            if (profile.DeviceNumber > 0)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    if (devices[i].DeviceId == profile.DeviceNumber) { chosen = devices[i]; break; }
                }
            }
            if (chosen == null && profile.DeviceNumber == 0)
                chosen = devices[0];
            if (chosen == null)
            {
                _isRunning = true;
                StatusText = "BLE-Sensor mit ID " + profile.DeviceNumber + " nicht gefunden (gekoppelt & aktiv?).";
                _logWarn(StatusText);
                return false;
            }

            string path = chosen.Path;
            _deviceId = chosen.DeviceId;
            IntPtr hDev = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hDev == IntPtr.Zero || hDev == new IntPtr(-1))
            {
                int err = Marshal.GetLastWin32Error();
                StatusText = "BLE-Gerät konnte nicht geöffnet werden (Win32 Fehler " + err + "). Brustgurt aktiv/angelegt?";
                _logWarn(StatusText);
                return false;
            }
            _deviceHandle = hDev;

            ushort svcCount = 0;
            BluetoothGATTGetServices(_deviceHandle, 0, null, out svcCount, BLUETOOTH_GATT_FLAG_NONE);
            if (svcCount == 0)
            {
                StopInternal();
                StatusText = "Keine BLE GATT-Services gefunden (Sensor evtl. im Standby).";
                _logWarn(StatusText);
                return false;
            }
            var services = new BTH_LE_GATT_SERVICE[svcCount];
            int hr = BluetoothGATTGetServices(_deviceHandle, svcCount, services, out svcCount, BLUETOOTH_GATT_FLAG_NONE);
            if (hr != 0)
            {
                StopInternal();
                StatusText = "BluetoothGATTGetServices fehlgeschlagen (0x" + hr.ToString("X8", CultureInfo.InvariantCulture) + ").";
                _logWarn(StatusText);
                return false;
            }

            BTH_LE_GATT_SERVICE hrService = services[0];
            for (int i = 0; i < svcCount; i++)
            {
                if (GetShortUuid(services[i].ServiceUuid) == 0x180D) { hrService = services[i]; break; }
            }

            ushort charCount = 0;
            BluetoothGATTGetCharacteristics(_deviceHandle, ref hrService, 0, null, out charCount, BLUETOOTH_GATT_FLAG_NONE);
            if (charCount == 0)
            {
                StopInternal();
                StatusText = "Keine BLE Heart-Rate Characteristics (0x2A37) gefunden.";
                _logWarn(StatusText);
                return false;
            }
            var chars = new BTH_LE_GATT_CHARACTERISTIC[charCount];
            hr = BluetoothGATTGetCharacteristics(_deviceHandle, ref hrService, charCount, chars, out charCount, BLUETOOTH_GATT_FLAG_NONE);
            if (hr != 0)
            {
                StopInternal();
                StatusText = "BluetoothGATTGetCharacteristics fehlgeschlagen (0x" + hr.ToString("X8", CultureInfo.InvariantCulture) + ").";
                _logWarn(StatusText);
                return false;
            }

            int hrCharIdx = -1;
            for (int i = 0; i < charCount; i++)
            {
                if (GetShortUuid(chars[i].CharacteristicUuid) == UuidHeartRateMeasurement) { hrCharIdx = i; break; }
            }
            if (hrCharIdx < 0)
            {
                StopInternal();
                StatusText = "Heart Rate Measurement Characteristic (0x2A37) nicht gefunden.";
                _logWarn(StatusText);
                return false;
            }

            BTH_LE_GATT_CHARACTERISTIC hrChar = chars[hrCharIdx];
            ushort descCount = 0;
            BluetoothGATTGetDescriptors(_deviceHandle, ref hrChar, 0, null, out descCount, BLUETOOTH_GATT_FLAG_NONE);
            if (descCount > 0)
            {
                var descs = new BTH_LE_GATT_DESCRIPTOR[descCount];
                if (BluetoothGATTGetDescriptors(_deviceHandle, ref hrChar, descCount, descs, out descCount, BLUETOOTH_GATT_FLAG_NONE) == 0)
                {
                    for (int i = 0; i < descCount; i++)
                    {
                        if (GetShortUuid(descs[i].DescriptorUuid) == UuidCccd)
                        {
                            var cccd = new BTH_LE_GATT_DESCRIPTOR_VALUE_CCCD
                            {
                                DescriptorType = 2,
                                DescriptorUuid = descs[i].DescriptorUuid,
                                IsSubscribeToNotification = true,
                                IsSubscribeToIndication = false,
                                DataSize = 0
                            };
                            BluetoothGATTSetDescriptorValue(_deviceHandle, ref descs[i], ref cccd, BLUETOOTH_GATT_FLAG_NONE);
                            break;
                        }
                    }
                }
            }

            _pinnedCallback = OnGattValueChanged;
            var reg = new BLUETOOTH_GATT_VALUE_CHANGED_EVENT_REGISTRATION
            {
                NumCharacteristics = 1,
                Characteristic = hrChar
            };
            hr = BluetoothGATTRegisterEvent(_deviceHandle, CharacteristicValueChangedEvent, ref reg, _pinnedCallback, IntPtr.Zero, out _eventHandle, BLUETOOTH_GATT_FLAG_NONE);
            if (hr != 0)
            {
                StopInternal();
                StatusText = "BLE Notification-Registrierung fehlgeschlagen (0x" + hr.ToString("X8", CultureInfo.InvariantCulture) + ").";
                _logWarn(StatusText);
                return false;
            }

            _isRunning = true;
            StatusText = "Aktiv (Bluetooth LE • ID " + _deviceId + ")";
            _logInfo("Bluetooth LE Herzfrequenz-Monitor gestartet (ID " + _deviceId + ").");
            return true;
        }

        private void OnGattValueChanged(int eventType, IntPtr eventOutParameter, IntPtr context)
        {
            try
            {
                if (eventOutParameter == IntPtr.Zero) return;
                // BLUETOOTH_GATT_VALUE_CHANGED_EVENT: ushort ChangedAttributeHandle (offset 0), IntPtr CharacteristicValue (offset IntPtr.Size)
                IntPtr valuePtr = Marshal.ReadIntPtr(eventOutParameter, IntPtr.Size);
                if (valuePtr == IntPtr.Zero) return;
                int dataSize = Marshal.ReadInt32(valuePtr, 0);
                if (dataSize < 2 || dataSize > 64) return;
                byte[] data = new byte[dataSize];
                Marshal.Copy(new IntPtr(valuePtr.ToInt64() + 4), data, 0, dataSize);
                if (TryParseBleHeartRateMeasurement(data, out int bpm))
                {
                    if (_manuallyDisconnected) return;
                    _lastBpm = bpm;
                    _onSample(new HeartRateSample
                    {
                        DeviceNumber = _deviceId,
                        SensorName = _sensorName,
                        SensorSlug = _sensorSlug,
                        IsPrimary = _isPrimary,
                        Bpm = bpm,
                        Connected = true,
                        TimestampUtc = DateTime.UtcNow
                    });
                }
            }
            catch { }
        }

        private void StopInternal()
        {
            _isRunning = false;
            if (_eventHandle != IntPtr.Zero)
            {
                try { BluetoothGATTUnregisterEvent(_eventHandle, BLUETOOTH_GATT_FLAG_NONE); } catch { }
                _eventHandle = IntPtr.Zero;
            }
            if (_deviceHandle != IntPtr.Zero)
            {
                try { CloseHandle(_deviceHandle); } catch { }
                _deviceHandle = IntPtr.Zero;
            }
            _pinnedCallback = null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                StopInternal();
                StatusText = "BLE gestoppt";
            }
        }
    }

    // =========================================================================
    // 3. STREAMER.BOT BRIDGE & STATE MANAGER
    // =========================================================================
    public class HeartRateBridgeService
    {
        private CPHInline _host;
        private readonly object _lock = new object();
        private readonly Dictionary<string, SensorRuntimeState> _lastStates = new Dictionary<string, SensorRuntimeState>(StringComparer.OrdinalIgnoreCase);

        public HeartRateBridgeService(CPHInline host)
        {
            _host = host;
        }

        public void UpdateHost(CPHInline host)
        {
            if (host == null) return;
            lock (_lock)
            {
                _host = host;
            }
        }

        public SensorRuntimeState GetSensorState(string slug)
        {
            if (string.IsNullOrWhiteSpace(slug)) return null;
            lock (_lock)
            {
                SensorRuntimeState st;
                if (_lastStates.TryGetValue(slug.Trim(), out st) && st != null)
                {
                    return new SensorRuntimeState
                    {
                        LastBpm = st.LastBpm,
                        Connected = st.Connected,
                        LastZone = st.LastZone,
                        LastPublishedUtc = st.LastPublishedUtc
                    };
                }
                return null;
            }
        }

        public void ClearStates()
        {
            lock (_lock)
            {
                _lastStates.Clear();
            }
        }

        private CPHInline GetHost()
        {
            lock (_lock)
            {
                return _host;
            }
        }

        public static string ClassifyZone(int bpm, PluginSettings settings)
        {
            if (settings == null) settings = PluginSettings.CreateDefaults();
            if (bpm >= settings.ZoneHighMin) return "high";
            if (bpm >= settings.ZoneElevatedMin) return "elevated";
            if (bpm >= settings.ZoneNormalMin) return "normal";
            return "resting";
        }

        public bool ProcessSample(HeartRateSample sample, PluginSettings settings, bool bypassThrottle = false)
        {
            if (sample == null || settings == null) return false;

            string key = string.IsNullOrEmpty(sample.SensorSlug) ? ("id_" + sample.DeviceNumber) : sample.SensorSlug;
            string zone = ClassifyZone(sample.Bpm, settings);
            DateTime now = sample.TimestampUtc == default(DateTime) ? DateTime.UtcNow : sample.TimestampUtc;
            string isoTs = now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            int delta = 0;
            bool shouldPublish = false;
            bool triggerZoneChanged = false;
            bool triggerThreshold = false;
            string previousZone = "";

            lock (_lock)
            {
                if (!_lastStates.TryGetValue(key, out SensorRuntimeState prev))
                {
                    prev = new SensorRuntimeState
                    {
                        DeviceNumber = sample.DeviceNumber,
                        Name = sample.SensorName,
                        Slug = key,
                        IsPrimary = sample.IsPrimary,
                        LastBpm = 0,
                        Connected = false,
                        LastZone = "",
                        LastPublishedUtc = DateTime.MinValue,
                        LastZoneTriggerUtc = DateTime.MinValue,
                        LastThresholdTriggerUtc = DateTime.MinValue
                    };
                    _lastStates[key] = prev;
                }

                bool valueChanged = (prev.LastBpm != sample.Bpm) || (prev.Connected != sample.Connected);
                double msSinceLast = (now - prev.LastPublishedUtc).TotalMilliseconds;
                int minInterval = Math.Max(100, settings.MinUpdateIntervalMs);

                if (bypassThrottle || valueChanged || msSinceLast >= minInterval)
                {
                    // Throttle rapid updates when only BPM jitters faster than MinUpdateIntervalMs
                    if (!bypassThrottle && prev.Connected == sample.Connected && msSinceLast < minInterval && prev.LastPublishedUtc != DateTime.MinValue)
                    {
                        return false;
                    }

                    delta = prev.LastBpm > 0 ? (sample.Bpm - prev.LastBpm) : 0;
                    previousZone = prev.LastZone;

                    if (sample.Connected && !string.IsNullOrEmpty(prev.LastZone) && !string.Equals(prev.LastZone, zone, StringComparison.OrdinalIgnoreCase))
                    {
                        if ((now - prev.LastZoneTriggerUtc).TotalSeconds >= Math.Max(0, settings.ZoneChangeCooldownSec))
                        {
                            triggerZoneChanged = true;
                            prev.LastZoneTriggerUtc = now;
                        }
                    }

                    if (sample.Connected && sample.Bpm >= settings.AlertThresholdBpm)
                    {
                        if ((now - prev.LastThresholdTriggerUtc).TotalSeconds >= Math.Max(0, settings.ThresholdCooldownSec))
                        {
                            triggerThreshold = true;
                            prev.LastThresholdTriggerUtc = now;
                        }
                    }

                    prev.LastBpm = sample.Bpm;
                    prev.Connected = sample.Connected;
                    prev.LastZone = zone;
                    prev.LastPublishedUtc = now;
                    shouldPublish = true;
                }
            }

            if (!shouldPublish) return false;

            CPHInline host = GetHost();
            if (host == null) return false;

            // 1. Write persistent Global Variables
            if (sample.IsPrimary)
            {
                host.SetGlobalTyped(settings.VarBpmName, sample.Bpm);
                host.SetGlobalTyped(settings.VarConnectedName, sample.Connected);
                host.SetGlobalTyped(settings.VarZoneName, zone);
                host.SetGlobalTyped(settings.VarLastUpdateName, isoTs);
            }
            string sensorPrefix = GlobalPrefix + "sensor_" + SanitizeSlug(key) + "_";
            host.SetGlobalTyped(sensorPrefix + "bpm", sample.Bpm);
            host.SetGlobalTyped(sensorPrefix + "connected", sample.Connected);
            host.SetGlobalTyped(sensorPrefix + "zone", zone);
            host.SetGlobalTyped(sensorPrefix + "last_update", isoTs);

            // 2. Broadcast WebSocket JSON Event
            if (settings.EnableWebSocketBroadcast)
            {
                var wsPayload = new
                {
                    @event = string.IsNullOrWhiteSpace(settings.WebSocketEventName) ? "heartrate:update" : settings.WebSocketEventName.Trim(),
                    data = new
                    {
                        bpm = sample.Bpm,
                        zone = zone,
                        connected = sample.Connected,
                        timestamp = isoTs,
                        sensorId = sample.DeviceNumber,
                        sensorName = sample.SensorName ?? "Sensor",
                        sensorSlug = key,
                        isPrimary = sample.IsPrimary
                    }
                };
                string json = JsonConvert.SerializeObject(wsPayload);
                host.BroadcastWebSocketJsonSafe(json);
            }

            // 3. Trigger follow-up Action (OnHeartRateUpdated)
            if (!string.IsNullOrWhiteSpace(settings.ActionOnUpdated))
            {
                host.TriggerFollowUpAction(settings.ActionOnUpdated, new Dictionary<string, object>
                {
                    { "bpm", sample.Bpm },
                    { "zone", zone },
                    { "connected", sample.Connected },
                    { "delta", delta },
                    { "timestamp", isoTs },
                    { "sensorId", (int)sample.DeviceNumber },
                    { "sensorName", sample.SensorName ?? "Sensor" },
                    { "sensorSlug", key },
                    { "isPrimary", sample.IsPrimary }
                });
            }

            // 4. Cooldown-protected Zone Changed Action
            if (triggerZoneChanged && !string.IsNullOrWhiteSpace(settings.ActionOnZoneChanged))
            {
                host.TriggerFollowUpAction(settings.ActionOnZoneChanged, new Dictionary<string, object>
                {
                    { "bpm", sample.Bpm },
                    { "zone", zone },
                    { "previousZone", previousZone },
                    { "connected", sample.Connected },
                    { "timestamp", isoTs },
                    { "sensorId", (int)sample.DeviceNumber },
                    { "sensorName", sample.SensorName ?? "Sensor" },
                    { "sensorSlug", key },
                    { "isPrimary", sample.IsPrimary }
                });
            }

            // 5. Cooldown-protected Threshold Reached Action
            if (triggerThreshold && !string.IsNullOrWhiteSpace(settings.ActionOnThresholdReached))
            {
                host.TriggerFollowUpAction(settings.ActionOnThresholdReached, new Dictionary<string, object>
                {
                    { "bpm", sample.Bpm },
                    { "threshold", settings.AlertThresholdBpm },
                    { "zone", zone },
                    { "connected", sample.Connected },
                    { "timestamp", isoTs },
                    { "sensorId", (int)sample.DeviceNumber },
                    { "sensorName", sample.SensorName ?? "Sensor" },
                    { "sensorSlug", key },
                    { "isPrimary", sample.IsPrimary }
                });
            }

            return true;
        }
    }

    // =========================================================================
    // 4. STREAMER.BOT ENTRY POINTS & LIFECYCLE
    // =========================================================================
    public void Init()
    {
        try
        {
            PluginSettings settings = LoadSettings();
            ResetHeartRateGlobalState(settings, false);
            if (settings != null && settings.AutoStartOnLaunch)
            {
                CPH.LogInfo(LogTag + " Auto-Start beim Streamer.bot-Start aktiviert — starte Herzfrequenz-Monitor...");
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { StartMonitor(); }
                    catch (Exception ex) { CPH.LogError(LogTag + " Auto-Start Fehler: " + SanitizeLogText(ex.Message)); }
                });
            }
        }
        catch (Exception ex)
        {
            CPH.LogError(LogTag + " Fehler in Init: " + SanitizeLogText(ex.Message));
        }
    }

    private void ResetHeartRateGlobalState(PluginSettings settings, bool broadcastOffline)
    {
        try
        {
            if (settings == null) settings = PluginSettings.CreateDefaults();
            string varBpm = string.IsNullOrWhiteSpace(settings.VarBpmName) ? VarDefaultBpm : settings.VarBpmName;
            string varConn = string.IsNullOrWhiteSpace(settings.VarConnectedName) ? VarDefaultConnected : settings.VarConnectedName;
            string varZone = string.IsNullOrWhiteSpace(settings.VarZoneName) ? VarDefaultZone : settings.VarZoneName;
            CPH.SetGlobalVar(varBpm, 0, true);
            CPH.SetGlobalVar(varConn, false, true);
            CPH.SetGlobalVar(varZone, "normal", true);

            HeartRateBridgeService bridge;
            lock (StateLock) { bridge = SharedBridge; }
            if (bridge != null) bridge.ClearStates();

            if (broadcastOffline && settings.EnableWebSocketBroadcast)
            {
                string wsEvent = string.IsNullOrWhiteSpace(settings.WebSocketEventName) ? "heartrate:update" : settings.WebSocketEventName;
                string isoTs = GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                string offlineJson = JsonConvert.SerializeObject(new
                {
                    @event = wsEvent,
                    data = new
                    {
                        bpm = 0,
                        zone = "normal",
                        connected = false,
                        timestamp = isoTs,
                        sensorId = 0,
                        sensorName = "Haupt-Sensor",
                        sensorSlug = "primary",
                        isPrimary = true
                    }
                });
                CPH.WebsocketBroadcastJson(offlineJson);
            }
        }
        catch { }
    }

    public bool Execute()
    {
        return StartMonitor();
    }

    public bool StartMonitor()
    {
        try
        {
            EnsurePluginDirectoryAndReadmeLink();
            PluginSettings effective = BuildEffectiveSettingsWithArgOverrides();
            EnsureBridge();

            if (string.Equals(effective.ConnectionMode, "ble", StringComparison.OrdinalIgnoreCase))
            {
                AntPlusHrmManager oldAnt = null;
                BleHeartRateMonitor oldBle = null;
                BleHeartRateMonitor newBle = null;
                lock (StateLock)
                {
                    oldAnt = SharedManager;
                    SharedManager = null;
                    oldBle = SharedBleMonitor;
                    newBle = new BleHeartRateMonitor(
                        sample => SharedBridge.ProcessSample(sample, effective),
                        m => CPH.LogInfo(LogTag + " " + SanitizeLogText(m)),
                        m => CPH.LogWarn(LogTag + " " + SanitizeLogText(m)));
                    SharedBleMonitor = newBle;
                }
                if (oldAnt != null) oldAnt.Dispose();
                if (oldBle != null) oldBle.Dispose();
                return newBle.Start(effective);
            }

            string keyHex = GetArgString("hrAntNetworkKey");
            if (string.IsNullOrEmpty(keyHex))
                keyHex = ReadSecretFile(AntNetworkKeyFileName);

            byte[] keyBytes;
            if (!TryParseAntNetworkKeyHex(keyHex, out keyBytes))
            {
                CPH.LogWarn(LogTag + " Kein gültiger ANT+ Network Key konfiguriert. Bitte in der Settings-GUI hinterlegen (Lizenzkonform).");
                return false;
            }

            string libDir = ResolveLibDirectory(effective.LibDirectory);
            lock (StateLock)
            {
                if (SharedManager != null)
                {
                    SharedManager.Dispose();
                    SharedManager = null;
                }
                string antDllCandidate = File.Exists(Path.Combine(libDir, "ANT_NET.dll"))
                    ? Path.Combine(libDir, "ANT_NET.dll")
                    : Path.Combine(libDir, "ANT_Managed_Library.dll");
                bool useX86Bridge = IntPtr.Size == 8 && IsPe32BitDll(antDllCandidate);
                IAntPlusTransport transport = useX86Bridge
                    ? (IAntPlusTransport)new AntX86BridgeTransport(
                        m => CPH.LogInfo(LogTag + " " + SanitizeLogText(m)),
                        m => CPH.LogWarn(LogTag + " " + SanitizeLogText(m)))
                    : (IAntPlusTransport)new AntManagedReflectionTransport(
                        m => CPH.LogInfo(LogTag + " " + SanitizeLogText(m)),
                        m => CPH.LogWarn(LogTag + " " + SanitizeLogText(m)));
                SharedManager = new AntPlusHrmManager(
                    transport,
                    sample => SharedBridge.ProcessSample(sample, effective),
                    (devId, bpm) =>
                    {
                        lock (StateLock)
                        {
                            LastScanDiscoveredId = devId;
                            LastScanDiscoveredBpm = bpm;
                            LastScanDiscoveredSeq++;
                            if (devId > 0)
                            {
                                ScanDiscoveredSensors[devId] = new ScanDiscoveredSensor
                                {
                                    DeviceNumber = devId,
                                    Name = "ANT+ Sensor #" + devId,
                                    Mode = "ant",
                                    LastBpm = bpm,
                                    LastSeenUtc = DateTime.UtcNow
                                };
                            }
                        }
                        CPH.LogInfo(LogTag + " Scan entdeckt: Sensor ID " + devId + " (" + bpm + " BPM)");
                    },
                    m => CPH.LogInfo(LogTag + " " + SanitizeLogText(m)),
                    m => CPH.LogWarn(LogTag + " " + SanitizeLogText(m)));
                return SharedManager.Start(effective, keyBytes, libDir);
            }
        }
        catch (Exception ex)
        {
            CPH.LogError(LogTag + " Fehler in StartMonitor: " + SanitizeLogText(ex.Message));
            return false;
        }
    }

    public bool StopMonitor()
    {
        try
        {
            AntPlusHrmManager toDispose = null;
            BleHeartRateMonitor bleToDispose = null;
            lock (StateLock)
            {
                toDispose = SharedManager;
                SharedManager = null;
                bleToDispose = SharedBleMonitor;
                SharedBleMonitor = null;
            }
            if (toDispose != null)
                toDispose.Dispose();
            if (bleToDispose != null)
                bleToDispose.Dispose();
            ResetHeartRateGlobalState(LoadSettings(), true);
            CPH.LogInfo(LogTag + " Herzfrequenz-Monitor gestoppt.");
            return true;
        }
        catch (Exception ex)
        {
            CPH.LogError(LogTag + " Fehler in StopMonitor: " + SanitizeLogText(ex.Message));
            return false;
        }
    }

    public bool SendTestBpm()
    {
        try
        {
            PluginSettings effective = BuildEffectiveSettingsWithArgOverrides();
            EnsureBridge();
            int bpm = GetArgInt("bpm", 98);
            bool connected = GetArgBool("connected", true);
            string slug = GetArgString("sensorSlug");
            if (string.IsNullOrEmpty(slug)) slug = "primary";
            string name = GetArgString("sensorName");
            if (string.IsNullOrEmpty(name)) name = "Haupt-Sensor";
            bool isPrimary = GetArgBool("isPrimary", true);

            var sample = new HeartRateSample
            {
                DeviceNumber = 42819,
                SensorName = name,
                SensorSlug = slug,
                IsPrimary = isPrimary,
                Bpm = bpm,
                Connected = connected,
                TimestampUtc = GetUtcNow()
            };
            bool ok = SharedBridge.ProcessSample(sample, effective, true);
            CPH.LogInfo(LogTag + " Test-BPM gesendet: " + bpm + " BPM (" + slug + ", published=" + ok + ")");
            return ok;
        }
        catch (Exception ex)
        {
            CPH.LogError(LogTag + " Fehler in SendTestBpm: " + SanitizeLogText(ex.Message));
            return false;
        }
    }

    public void Dispose()
    {
        try { StopMonitor(); } catch { }
    }

    private void EnsureBridge()
    {
        lock (StateLock)
        {
            if (SharedBridge == null)
                SharedBridge = new HeartRateBridgeService(this);
            else
                SharedBridge.UpdateHost(this);
        }
    }

    private PluginSettings BuildEffectiveSettingsWithArgOverrides()
    {
        PluginSettings s = LoadSettings().Clone();
        string vBpm = GetArgString("hrVarBpm");
        if (!string.IsNullOrEmpty(vBpm)) s.VarBpmName = vBpm;
        string vConn = GetArgString("hrVarConnected");
        if (!string.IsNullOrEmpty(vConn)) s.VarConnectedName = vConn;
        string vZone = GetArgString("hrVarZone");
        if (!string.IsNullOrEmpty(vZone)) s.VarZoneName = vZone;
        string vLast = GetArgString("hrVarLastUpdate");
        if (!string.IsNullOrEmpty(vLast)) s.VarLastUpdateName = vLast;
        string actUpd = GetArgString("hrActionOnUpdated");
        if (!string.IsNullOrEmpty(actUpd)) s.ActionOnUpdated = actUpd;
        string actZone = GetArgString("hrActionOnZoneChanged");
        if (!string.IsNullOrEmpty(actZone)) s.ActionOnZoneChanged = actZone;
        string actThr = GetArgString("hrActionOnThresholdReached");
        if (!string.IsNullOrEmpty(actThr)) s.ActionOnThresholdReached = actThr;
        string wsEv = GetArgString("hrWebSocketEvent");
        if (!string.IsNullOrEmpty(wsEv)) s.WebSocketEventName = wsEv;
        int minMs = GetArgInt("hrMinUpdateIntervalMs", -1);
        if (minMs >= 100) s.MinUpdateIntervalMs = minMs;
        int thrBpm = GetArgInt("hrAlertThresholdBpm", -1);
        if (thrBpm >= 40) s.AlertThresholdBpm = thrBpm;
        return s;
    }

    private static readonly object FollowUpActionLock = new object();

    internal void SetGlobalTyped(string varName, object value)
    {
        if (string.IsNullOrWhiteSpace(varName)) return;
        try { CPH.SetGlobalVar(varName, value, true); }
        catch (Exception ex) { try { CPH.LogError(LogTag + " SetGlobalVar '" + varName + "' fehlgeschlagen: " + SanitizeLogText(ex.Message)); } catch { } }
    }

    internal void BroadcastWebSocketJsonSafe(string json)
    {
        if (string.IsNullOrEmpty(json)) return;
        try { CPH.WebsocketBroadcastJson(json); }
        catch (Exception ex) { try { CPH.LogError(LogTag + " WebsocketBroadcastJson fehlgeschlagen: " + SanitizeLogText(ex.Message)); } catch { } }
    }

    internal void TriggerFollowUpAction(string actionName, Dictionary<string, object> payloadArgs)
    {
        if (string.IsNullOrWhiteSpace(actionName)) return;
        lock (FollowUpActionLock)
        {
            try
            {
                if (payloadArgs != null)
                {
                    foreach (var kv in payloadArgs)
                        CPH.SetArgument(kv.Key, kv.Value);
                }
                CPH.RunAction(actionName, true);
            }
            catch (Exception ex)
            {
                try { CPH.LogWarn(LogTag + " Follow-up Action '" + actionName + "' konnte nicht gestartet werden: " + SanitizeLogText(ex.Message)); } catch { }
            }
        }
    }

    // =========================================================================
    // 5. ATOMIC SETTINGS PERSISTENCE, BACKUP ROTATION & FAIL-CLOSED DPAPI
    // =========================================================================
    protected virtual string GetBaseDirectory() { return AppDomain.CurrentDomain.BaseDirectory; }
    protected virtual string GetPluginRootDirectory() { return Path.Combine(Path.Combine(GetBaseDirectory(), PluginsRootFolderName), GitHubRepoName); }
    protected virtual string GetDataDirectory() { return Path.Combine(GetPluginRootDirectory(), PluginDataFolderName); }
    protected virtual string GetSettingsBackupsDirectory() { return Path.Combine(GetDataDirectory(), PluginBackupsFolderName); }
    protected virtual string GetSettingsFilePath() { return Path.Combine(GetDataDirectory(), PluginSettingsFileName); }
    protected virtual string GetUpdateOutputDirectory() { return Path.Combine(GetPluginRootDirectory(), PluginUpdatesFolderName); }
    protected virtual string GetUpdateVersionDirectory(string folderName) { return Path.Combine(GetUpdateOutputDirectory(), folderName); }
    protected virtual DateTime GetUtcNow() { return DateTime.UtcNow; }

    private string ResolveLibDirectory(string configured)
    {
        if (string.IsNullOrWhiteSpace(configured) || configured.Trim() == @".\lib")
            return Path.Combine(GetPluginRootDirectory(), PluginLibFolderName);
        if (Path.IsPathRooted(configured))
            return configured;
        return Path.GetFullPath(Path.Combine(GetPluginRootDirectory(), configured));
    }

    protected virtual bool HasSettingsFile()
    {
        try { return File.Exists(GetSettingsFilePath()); }
        catch { return false; }
    }

    private PluginSettings NormalizeSettings(PluginSettings raw)
    {
        PluginSettings s = raw != null ? raw.Clone() : new PluginSettings();
        s.Language = NormalizeLanguage(s.Language);
        s.UpdateChannel = NormalizeUpdateChannel(s.UpdateChannel);
        if (s.CustomMessages == null)
            s.CustomMessages = new Dictionary<string, string>(StringComparer.Ordinal);
        if (s.MinUpdateIntervalMs < 100) s.MinUpdateIntervalMs = 100;
        if (s.ReconnectDelayMs < 1000) s.ReconnectDelayMs = 1000;
        if (s.SignalTimeoutMs < 3000) s.SignalTimeoutMs = 3000;
        if (s.ZoneNormalMin < 30) s.ZoneNormalMin = 70;
        if (s.ZoneElevatedMin <= s.ZoneNormalMin) s.ZoneElevatedMin = s.ZoneNormalMin + 25;
        if (s.ZoneHighMin <= s.ZoneElevatedMin) s.ZoneHighMin = s.ZoneElevatedMin + 25;
        if (s.AlertThresholdBpm < 40) s.AlertThresholdBpm = 140;
        if (string.IsNullOrWhiteSpace(s.VarBpmName)) s.VarBpmName = VarDefaultBpm;
        if (string.IsNullOrWhiteSpace(s.VarConnectedName)) s.VarConnectedName = VarDefaultConnected;
        if (string.IsNullOrWhiteSpace(s.VarZoneName)) s.VarZoneName = VarDefaultZone;
        if (string.IsNullOrWhiteSpace(s.VarLastUpdateName)) s.VarLastUpdateName = VarDefaultLastUpdate;
        if (string.IsNullOrWhiteSpace(s.WebSocketEventName)) s.WebSocketEventName = "heartrate:update";
        if (string.IsNullOrWhiteSpace(s.LibDirectory)) s.LibDirectory = @".\lib";

        if (s.SavedSensors == null)
        {
            s.SavedSensors = new List<SensorProfile>();
        }
        bool hasPrimary = false;
        for (int i = 0; i < s.SavedSensors.Count; i++)
        {
            SensorProfile p = s.SavedSensors[i];
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = "Sensor " + (i + 1);
            p.Slug = SanitizeSlug(string.IsNullOrWhiteSpace(p.Slug) ? p.Name : p.Slug);
            if (p.IsPrimary)
            {
                if (!hasPrimary) hasPrimary = true;
                else p.IsPrimary = false;
            }
        }
        if (!hasPrimary && s.SavedSensors.Count > 0)
            s.SavedSensors[0].IsPrimary = true;
        return s;
    }

    protected PluginSettings LoadSettings(bool forceReload = false)
    {
        string path = GetSettingsFilePath();
        lock (StateLock)
        {
            try
            {
                if (File.Exists(path))
                {
                    DateTime writeUtc = File.GetLastWriteTimeUtc(path);
                    if (!forceReload &&
                        CachedSettings != null &&
                        string.Equals(CachedSettingsPath, path, StringComparison.OrdinalIgnoreCase) &&
                        writeUtc == CachedSettingsWriteUtc)
                    {
                        return CachedSettings;
                    }
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    PluginSettings loaded = JsonConvert.DeserializeObject<PluginSettings>(json);
                    CachedSettings = NormalizeSettings(loaded);
                    CachedSettingsWriteUtc = writeUtc;
                    CachedSettingsPath = path;
                    return CachedSettings;
                }
            }
            catch (Exception ex)
            {
                CPH.LogWarn(LogTag + " Failed to read settings.json: " + SanitizeLogText(ex.Message));
            }

            PluginSettings defaults = new PluginSettings();
            if (HasLegacySettings())
            {
                ApplyLegacySettingsTo(defaults);
                try { SaveSettingsInternal(defaults, false); } catch { }
            }
            CachedSettings = NormalizeSettings(defaults);
            CachedSettingsPath = path;
            if (!File.Exists(path)) CachedSettingsWriteUtc = DateTime.MinValue;
            return CachedSettings;
        }
    }

    protected bool HasLegacySettings()
    {
        if (!string.IsNullOrEmpty(GetGlobalStringRaw(VarLanguage))) return true;
        if (!string.IsNullOrEmpty(GetGlobalStringRaw(VarCheckForUpdates))) return true;
        if (!string.IsNullOrEmpty(GetGlobalStringRaw(VarUpdateChannel))) return true;
        return false;
    }

    private void ApplyLegacySettingsTo(PluginSettings target)
    {
        if (target == null) return;
        string legacyLang = GetGlobalStringRaw(VarLanguage);
        if (!string.IsNullOrEmpty(legacyLang)) target.Language = NormalizeLanguage(legacyLang);
        string legacyCheck = GetGlobalStringRaw(VarCheckForUpdates);
        if (!string.IsNullOrEmpty(legacyCheck)) target.CheckForUpdates = ParseBoolLoose(legacyCheck, true);
        string legacyNotify = GetGlobalStringRaw(VarUpdateNotifyChat);
        if (!string.IsNullOrEmpty(legacyNotify)) target.UpdateNotifyChat = ParseBoolLoose(legacyNotify, true);
        string legacyChan = GetGlobalStringRaw(VarUpdateChannel);
        if (!string.IsNullOrEmpty(legacyChan)) target.UpdateChannel = NormalizeUpdateChannel(legacyChan);
    }

    protected bool SaveSettings(PluginSettings settings)
    {
        lock (StateLock)
        {
            return SaveSettingsInternal(settings, true);
        }
    }

    private bool SaveSettingsInternal(PluginSettings settings, bool createBackup)
    {
        try
        {
            EnsurePluginDirectoryAndReadmeLink();
            PluginSettings normalized = NormalizeSettings(settings);
            string dataDir = GetDataDirectory();
            Directory.CreateDirectory(dataDir);

            string settingsPath = GetSettingsFilePath();
            if (createBackup && File.Exists(settingsPath))
            {
                try
                {
                    string backupsDir = GetSettingsBackupsDirectory();
                    Directory.CreateDirectory(backupsDir);
                    string stamp = GetUtcNow().ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                    string backupPath = Path.Combine(backupsDir, "settings_" + stamp + ".json");
                    File.Copy(settingsPath, backupPath, true);

                    string[] existingBackups = Directory.GetFiles(backupsDir, "settings_*.json");
                    if (existingBackups.Length > MaxSettingsBackups)
                    {
                        Array.Sort(existingBackups, StringComparer.OrdinalIgnoreCase);
                        int toDelete = existingBackups.Length - MaxSettingsBackups;
                        for (int i = 0; i < toDelete; i++)
                        {
                            try { File.Delete(existingBackups[i]); } catch { }
                        }
                    }
                }
                catch { }
            }

            string json = JsonConvert.SerializeObject(normalized, Formatting.Indented);
            string tmpPath = settingsPath + ".tmp";
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            if (File.Exists(settingsPath))
                File.Replace(tmpPath, settingsPath, null);
            else
                File.Move(tmpPath, settingsPath);

            CachedSettings = normalized;
            CachedSettingsWriteUtc = File.GetLastWriteTimeUtc(settingsPath);
            CachedSettingsPath = settingsPath;

            SetVar(VarLanguage, normalized.Language);
            SetVar(VarCheckForUpdates, normalized.CheckForUpdates ? "true" : "false");
            SetVar(VarUpdateNotifyChat, normalized.UpdateNotifyChat ? "true" : "false");
            SetVar(VarUpdateChannel, normalized.UpdateChannel);
            SetVar(VarScriptVersion, ScriptVersion);
            return true;
        }
        catch (Exception ex)
        {
            CPH.LogError(LogTag + " Failed to save settings.json: " + SanitizeLogText(ex.Message));
            return false;
        }
    }

    protected bool IsDebugModeEnabled()
    {
        try
        {
            PluginSettings s = LoadSettings();
            return s != null && s.DebugMode;
        }
        catch { return false; }
    }

    protected void LogDebug(string message)
    {
        if (string.IsNullOrEmpty(message) || !IsDebugModeEnabled()) return;
        try { CPH.LogInfo(LogTag + " [DEBUG] " + SanitizeLogText(message)); } catch { }
    }

    // Fail-closed DPAPI secret file helpers (NEVER write plaintext fallback!)
    private const string DpapiSecretPrefix = "dpapi:";

    private static bool ResolveProtectedDataTypes(out Type pdType, out Type scopeType)
    {
        const string strongAsm = "System.Security, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";
        pdType = Type.GetType("System.Security.Cryptography.ProtectedData, " + strongAsm, false);
        scopeType = Type.GetType("System.Security.Cryptography.DataProtectionScope, " + strongAsm, false);
        if (pdType == null || scopeType == null)
        {
            try
            {
                Assembly asm = Assembly.Load(strongAsm);
                if (asm != null)
                {
                    pdType = asm.GetType("System.Security.Cryptography.ProtectedData", false);
                    scopeType = asm.GetType("System.Security.Cryptography.DataProtectionScope", false);
                }
            }
            catch { }
        }
        return pdType != null && scopeType != null;
    }

    private static bool TryProtectSecretDpapi(string plainText, out string protectedText)
    {
        protectedText = null;
        try
        {
            if (!ResolveProtectedDataTypes(out Type pdType, out Type scopeType)) return false;
            object scope = Enum.Parse(scopeType, "CurrentUser");
            MethodInfo m = pdType.GetMethod("Protect", new Type[] { typeof(byte[]), typeof(byte[]), scopeType });
            if (m == null) return false;
            byte[] cipher = (byte[])m.Invoke(null, new object[] { new UTF8Encoding(false).GetBytes(plainText), null, scope });
            if (cipher == null || cipher.Length == 0) return false;
            protectedText = DpapiSecretPrefix + Convert.ToBase64String(cipher);
            return true;
        }
        catch { return false; }
    }

    private static bool TryUnprotectSecretDpapi(string storedText, out string plainText)
    {
        plainText = null;
        try
        {
            if (string.IsNullOrEmpty(storedText) || !storedText.StartsWith(DpapiSecretPrefix, StringComparison.Ordinal)) return false;
            if (!ResolveProtectedDataTypes(out Type pdType, out Type scopeType)) return false;
            object scope = Enum.Parse(scopeType, "CurrentUser");
            MethodInfo m = pdType.GetMethod("Unprotect", new Type[] { typeof(byte[]), typeof(byte[]), scopeType });
            if (m == null) return false;
            byte[] cipher = Convert.FromBase64String(storedText.Substring(DpapiSecretPrefix.Length).Trim());
            byte[] plain = (byte[])m.Invoke(null, new object[] { cipher, null, scope });
            if (plain == null) return false;
            plainText = new UTF8Encoding(false).GetString(plain);
            return true;
        }
        catch { return false; }
    }

    protected string ReadSecretFile(string fileName)
    {
        try
        {
            string safeName = Path.GetFileName(fileName ?? "");
            if (string.IsNullOrEmpty(safeName)) return "";
            string path = Path.Combine(GetDataDirectory(), safeName);
            if (!File.Exists(path)) return "";
            string raw = StripControlChars(File.ReadAllText(path, Encoding.UTF8)).Trim();
            if (raw.StartsWith(DpapiSecretPrefix, StringComparison.Ordinal))
            {
                return TryUnprotectSecretDpapi(raw, out string decrypted)
                    ? StripControlChars(decrypted).Trim()
                    : "";
            }
            if (!string.IsNullOrEmpty(raw))
            {
                try { SaveSecretFile(safeName, raw); } catch { }
            }
            return raw;
        }
        catch { return ""; }
    }

    protected bool SaveSecretFile(string fileName, string secretValue)
    {
        try
        {
            string safeName = Path.GetFileName(fileName ?? "");
            if (string.IsNullOrEmpty(safeName)) return false;
            string dataDir = GetDataDirectory();
            Directory.CreateDirectory(dataDir);
            string path = Path.Combine(dataDir, safeName);
            string cleaned = StripControlChars(secretValue ?? "").Trim();
            if (string.IsNullOrEmpty(cleaned))
            {
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            // Fail-closed DPAPI: NEVER write plaintext fallback!
            if (!TryProtectSecretDpapi(cleaned, out string dpapiText))
            {
                CPH.LogError(LogTag + " DPAPI-Verschlüsselung nicht verfügbar — Secret '" + safeName + "' wurde aus Sicherheitsgründen NICHT gespeichert.");
                return false;
            }
            string tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, dpapiText, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmpPath, path, null);
            else File.Move(tmpPath, path);
            return true;
        }
        catch (Exception ex)
        {
            CPH.LogWarn(LogTag + " Failed to save secret file: " + SanitizeLogText(ex.Message));
            return false;
        }
    }

    // =========================================================================
    // 6. 8-LANGUAGE (+ CUSTOM) i18n SYSTEM
    // =========================================================================
    private static readonly string[] CustomMessageKeys = new string[]
    {
        "hrMsgUpdateAvailable",
        "hrMsgUpdateUpToDate",
        "hrMsgUpdateCheckFailed",
        "hrMsgUpdateDenied",
        "hrMsgUpdateDownloadSuccess",
        "hrMsgUpdateDownloadFileOnly",
        "hrMsgUpdateDownloadFailed",
        "hrMsgUpdateDownloadDenied"
    };

    // =========================================================================
    // MULTILINGUAL WPF GUI ENGINE (8 Languages + OS Auto-Detection + custom->en)
    // =========================================================================
    protected virtual string GetOsCultureName()
    {
        try
        {
            var ui = CultureInfo.CurrentUICulture;
            if (ui != null && !string.IsNullOrEmpty(ui.Name)) return ui.Name;
            var inst = CultureInfo.InstalledUICulture;
            if (inst != null && !string.IsNullOrEmpty(inst.Name)) return inst.Name;
        }
        catch { }
        return "en";
    }

    protected string DetectSystemLanguage()
    {
        string raw = (GetOsCultureName() ?? "").Trim().ToLowerInvariant().Replace("_", "-");
        if (string.IsNullOrEmpty(raw)) return "en";
        if (raw == "de" || raw.StartsWith("de-")) return "de";
        if (raw == "en" || raw.StartsWith("en-")) return "en";
        if (raw == "es" || raw.StartsWith("es-")) return "es";
        if (raw == "fr" || raw.StartsWith("fr-")) return "fr";
        if (raw == "pt" || raw.StartsWith("pt-")) return "pt-br";
        if (raw == "tr" || raw.StartsWith("tr-")) return "tr";
        if (raw == "nl" || raw.StartsWith("nl-")) return "nl";
        if (raw == "pl" || raw.StartsWith("pl-")) return "pl";
        return "en";
    }

    protected string ResolveGuiLanguage(string lang)
    {
        string normalized = NormalizeLanguage(lang);
        return normalized == "custom" ? "en" : normalized;
    }

    private static int GetGuiLangIndex(string lang)
    {
        if (string.IsNullOrEmpty(lang)) return 1;
        switch (lang.Trim().ToLowerInvariant())
        {
            case "de": return 0;
            case "en": return 1;
            case "es": return 2;
            case "fr": return 3;
            case "pt-br": return 4;
            case "tr": return 5;
            case "nl": return 6;
            case "pl": return 7;
            default: return 1;
        }
    }

    // [0]=de, [1]=en, [2]=es, [3]=fr, [4]=pt-br, [5]=tr, [6]=nl, [7]=pl
    private static readonly Dictionary<string, string[]> GuiTexts = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["hdr_title"] = new[] { "❤️ Heart Rate Settings", "❤️ Heart Rate Settings", "❤️ Ajustes de Frecuencia Cardíaca", "❤️ Paramètres Fréquence Cardiaque", "❤️ Configurações Heart Rate", "❤️ Kalp Atışı Ayarları", "❤️ Heart Rate Instellingen", "❤️ Ustawienia Tętna" },
        ["hdr_chan_dev"] = new[] { "CHANNEL: DEV", "CHANNEL: DEV", "CANAL: DEV", "CANAL : DEV", "CANAL: DEV", "KANAL: DEV", "KANAAL: DEV", "KANAŁ: DEV" },
        ["hdr_chan_stable"] = new[] { "CHANNEL: STABLE", "CHANNEL: STABLE", "CANAL: STABLE", "CANAL : STABLE", "CANAL: STABLE", "KANAL: STABLE", "KANAAL: STABLE", "KANAŁ: STABLE" },
        ["nav_0"] = new[] { "1. Sensor & Zonen", "1. Sensor & Zones", "1. Sensor y Zonas", "1. Capteur & Zones", "1. Sensor e Zonas", "1. Sensör ve Bölgeler", "1. Sensor & Zones", "1. Czujnik i Strefy" },
        ["nav_1"] = new[] { "2. Sprache & Texte", "2. Language & Texts", "2. Idioma y Textos", "2. Langue & Textes", "2. Idioma e Textos", "2. Dil ve Metinler", "2. Taal & Teksten", "2. Język i Teksty" },
        ["nav_2"] = new[] { "3. Update & Kanal", "3. Update & Channel", "3. Actualización y Canal", "3. Mise à jour & Canal", "3. Atualização e Canal", "3. Güncelleme ve Kanal", "3. Update & Kanaal", "3. Aktualizacja i Kanał" },
        ["nav_3"] = new[] { "4. System & Status", "4. System & Status", "4. Sistema y Estado", "4. Système & Statut", "4. Sistema e Status", "4. Sistem ve Durum", "4. Systeem & Status", "4. System i Status" },
        ["nav_4"] = new[] { "5. Changelog", "5. Changelog", "5. Historial", "5. Changelog", "5. Changelog", "5. Değişiklikler", "5. Changelog", "5. Zmiany" },
        ["btn_defaults"] = new[] { "↺ Standardwerte", "↺ Defaults", "↺ Predeterminados", "↺ Par défaut", "↺ Padrões", "↺ Varsayılanlar", "↺ Standaard", "↺ Domyślne" },
        ["btn_close"] = new[] { "Schließen", "Close", "Cerrar", "Fermer", "Fechar", "Kapat", "Sluiten", "Zamknij" },
        ["btn_save"] = new[] { "💾 Speichern", "💾 Save", "💾 Guardar", "💾 Enregistrer", "💾 Salvar", "💾 Kaydet", "💾 Opslaan", "💾 Zapisz" },
        ["subtab_sensors"] = new[] { "❤️ Sensoren & ANT+", "❤️ Sensors & ANT+", "❤️ Sensores y ANT+", "❤️ Capteurs & ANT+", "❤️ Sensores e ANT+", "❤️ Sensörler ve ANT+", "❤️ Sensoren & ANT+", "❤️ Czujniki i ANT+" },
        ["subtab_zones"] = new[] { "⚡ Zonen & Alerts", "⚡ Zones & Alerts", "⚡ Zonas y Alertas", "⚡ Zones & Alertes", "⚡ Zonas e Alertas", "⚡ Bölgeler ve Uyarılar", "⚡ Zones & Meldingen", "⚡ Strefy i Alerty" },
        ["subtab_sim"] = new[] { "🧪 Live-Simulator", "🧪 Live Simulator", "🧪 Simulador en vivo", "🧪 Simulateur en direct", "🧪 Simulador ao vivo", "🧪 Canlı Simülatör", "🧪 Live-simulator", "🧪 Symulator na żywo" },
        ["subtab_vars"] = new[] { "🔧 Erweitert (Variablen)", "🔧 Advanced (Variables)", "🔧 Avanzado (Variables)", "🔧 Avancé (Variables)", "🔧 Avançado (Variáveis)", "🔧 Gelişmiş (Değişkenler)", "🔧 Geavanceerd (Variabelen)", "🔧 Zaawansowane (Zmienne)" },
        ["t1_sensors_title"] = new[] { "❤️ GESPEICHERTE ANT+ SENSOREN (BIS ZU 8)", "❤️ SAVED ANT+ SENSORS (UP TO 8)", "❤️ SENSORES ANT+ GUARDADOS (HASTA 8)", "❤️ CAPTEURS ANT+ ENREGISTRÉS (JUSQU'À 8)", "❤️ SENSORES ANT+ SALVOS (ATÉ 8)", "❤️ KAYITLI ANT+ SENSÖRLERİ (EN FAZLA 8)", "❤️ OPGESLAGEN ANT+ SENSOREN (TOT 8)", "❤️ ZAPISANE CZUJNIKI ANT+ (DO 8)" },
        ["t1_btn_scan"] = new[] { "+ Scannen", "+ Scan", "+ Escanear", "+ Scanner", "+ Escanear", "+ Tara", "+ Scannen", "+ Skanuj" },
        ["t1_btn_conn"] = new[] { "Verbinden", "Connect", "Conectar", "Connecter", "Conectar", "Bağlan", "Verbinden", "Połącz" },
        ["t1_btn_disc"] = new[] { "Trennen", "Disconnect", "Desconectar", "Déconnecter", "Desconectar", "Bağlantıyı Kes", "Verbreken", "Rozłącz" },
        ["t1_btn_primary"] = new[] { "★ Primary", "★ Primary", "★ Principal", "★ Principal", "★ Principal", "★ Birincil", "★ Primair", "★ Główny" },
        ["t1_btn_edit"] = new[] { "✎ Bearbeiten", "✎ Edit", "✎ Editar", "✎ Modifier", "✎ Editar", "✎ Düzenle", "✎ Bewerken", "✎ Edytuj" },
        ["t1_btn_del"] = new[] { "Löschen", "Delete", "Eliminar", "Supprimer", "Excluir", "Sil", "Verwijderen", "Usuń" },
        ["t1_add_lbl"] = new[] { "Neuen Sensor manuell anlegen (Name / ANT+ ID):", "Add new sensor manually (Name / ANT+ ID):", "Añadir sensor manualmente (Nombre / ID ANT+):", "Ajouter un capteur manuellement (Nom / ID ANT+) :", "Adicionar sensor manualmente (Nome / ID ANT+):", "Yeni sensörü manuel ekle (Ad / ANT+ ID):", "Nieuwe sensor handmatig toevoegen (Naam / ANT+ ID):", "Dodaj czujnik ręcznie (Nazwa / ANT+ ID):" },
        ["t1_btn_add"] = new[] { "Hinzufügen", "Add", "Añadir", "Ajouter", "Adicionar", "Ekle", "Toevoegen", "Dodaj" },
        ["t1_conn_title"] = new[] { "📡 VERBINDUNG, ANT+ / BLUETOOTH LE & BRIDGE", "📡 CONNECTION, ANT+ / BLUETOOTH LE & BRIDGE", "📡 CONEXIÓN, ANT+ / BLUETOOTH LE Y BRIDGE", "📡 CONNEXION, ANT+ / BLUETOOTH LE & BRIDGE", "📡 CONEXÃO, ANT+ / BLUETOOTH LE E BRIDGE", "📡 BAĞLANTI, ANT+ / BLUETOOTH LE VE KÖPRÜ", "📡 VERBINDING, ANT+ / BLUETOOTH LE & BRIDGE", "📡 POŁĄCZENIE, ANT+ / BLUETOOTH LE I MOSTEK" },
        ["t1_mode_lbl"] = new[] { "Verbindungsmodus:", "Connection Mode:", "Modo de conexión:", "Mode de connexion :", "Modo de conexão:", "Bağlantı Modu:", "Verbindingsmodus:", "Tryb połączenia:" },
        ["t1_usb_lbl"] = new[] { "USB-Stick Index:", "USB Stick Index:", "Índice de USB:", "Index clé USB :", "Índice USB:", "USB Çubuğu İndeksi:", "USB-stick index:", "Indeks klucza USB:" },
        ["t1_interval_lbl"] = new[] { "Min. Update-Intervall (ms):", "Min. Update Interval (ms):", "Intervalo mín. de actualización (ms):", "Intervalle min. de mise à jour (ms) :", "Intervalo mín. de atualização (ms):", "Min. Güncelleme Aralığı (ms):", "Min. update-interval (ms):", "Min. interwał aktualizacji (ms):" },
        ["t1_ws_lbl"] = new[] { "WebSocket Event-Name:", "WebSocket Event Name:", "Nombre de evento WebSocket:", "Nom d'événement WebSocket :", "Nome do evento WebSocket:", "WebSocket Olay Adı:", "WebSocket eventnaam:", "Nazwa zdarzenia WebSocket:" },
        ["t1_chk_autostart"] = new[] { "Beim Start von Streamer.bot automatisch verbinden", "Auto-connect on Streamer.bot startup", "Conectar automáticamente al iniciar Streamer.bot", "Connexion automatique au démarrage de Streamer.bot", "Conectar automaticamente ao iniciar o Streamer.bot", "Streamer.bot başlangıcında otomatik bağlan", "Automatisch verbinden bij opstarten Streamer.bot", "Łącz automatycznie przy starcie Streamer.bot" },
        ["t1_chk_autoreconn"] = new[] { "Auto-Reconnect bei Verbindungsverlust", "Auto-reconnect on connection loss", "Reconexión automática al perder conexión", "Reconnexion automatique en cas de perte", "Reconexão automática ao perder conexão", "Bağlantı koptuğunda otomatik yeniden bağlan", "Automatisch opnieuw verbinden bij verlies", "Automatyczne ponowne łączenie po rozłączeniu" },
        ["t1_chk_ws"] = new[] { "WebSocket-Broadcast aktivieren", "Enable WebSocket broadcast", "Activar difusión WebSocket", "Activer la diffusion WebSocket", "Ativar transmissão WebSocket", "WebSocket yayınını etkinleştir", "WebSocket-broadcast inschakelen", "Włącz rozgłaszanie WebSocket" },
        ["t1_antkey_lbl"] = new[] { "ANT+ Network Key (Hex, lokal DPAPI-verschlüsselt):", "ANT+ Network Key (Hex, locally DPAPI-encrypted):", "Clave de red ANT+ (Hex, cifrada DPAPI localmente):", "Clé réseau ANT+ (Hex, chiffrée DPAPI localement) :", "Chave de rede ANT+ (Hex, criptografada DPAPI):", "ANT+ Ağ Anahtarı (Hex, yerel DPAPI şifreli):", "ANT+ Network Key (Hex, lokaal DPAPI-versleuteld):", "Klucz sieciowy ANT+ (Hex, szyfrowany DPAPI):" },
        ["t1_antkey_tip"] = new[] { "Key anzeigen / verbergen", "Show / hide key", "Mostrar / ocultar clave", "Afficher / masquer la clé", "Mostrar / ocultar chave", "Anahtarı göster / gizle", "Key tonen / verbergen", "Pokaż / ukryj klucz" },
        ["t1_btn_savekey"] = new[] { "🔒 Key speichern", "🔒 Save Key", "🔒 Guardar clave", "🔒 Enregistrer la clé", "🔒 Salvar chave", "🔒 Anahtarı Kaydet", "🔒 Key opslaan", "🔒 Zapisz klucz" },
        ["t1_zones_title"] = new[] { "⚡ HERZFREQUENZZONEN & COOLDOWNS", "⚡ HEART RATE ZONES & COOLDOWNS", "⚡ ZONAS DE FRECUENCIA Y COOLDOWNS", "⚡ ZONES CARDIAQUES & DÉLAIS", "⚡ ZONAS CARDÍACAS E COOLDOWNS", "⚡ KALP ATIŞI BÖLGELERİ VE BEKLEME", "⚡ HARTSLAGZONES & COOLDOWNS", "⚡ STREFY TĘTNA I COOLDOWNY" },
        ["t1_zone_normal"] = new[] { "Normal ab (BPM):", "Normal from (BPM):", "Normal desde (BPM):", "Normal dès (BPM) :", "Normal a partir de (BPM):", "Normal başlangıç (BPM):", "Normaal vanaf (BPM):", "Normalne od (BPM):" },
        ["t1_zone_elev"] = new[] { "Elevated ab (BPM):", "Elevated from (BPM):", "Elevado desde (BPM):", "Élevé dès (BPM) :", "Elevado a partir de (BPM):", "Yüksek başlangıç (BPM):", "Verhoogd vanaf (BPM):", "Podwyższone od (BPM):" },
        ["t1_zone_high"] = new[] { "High ab (BPM):", "High from (BPM):", "Alto desde (BPM):", "Haut dès (BPM) :", "Alto a partir de (BPM):", "Çok yüksek başlangıç (BPM):", "Hoog vanaf (BPM):", "Wysokie od (BPM):" },
        ["t1_alert_thresh"] = new[] { "Alert-Schwellenwert (BPM):", "Alert Threshold (BPM):", "Umbral de alerta (BPM):", "Seuil d'alerte (BPM) :", "Limite de alerta (BPM):", "Uyarı Eşiği (BPM):", "Waarschuwingsdrempel (BPM):", "Próg alertu (BPM):" },
        ["t1_zone_cd"] = new[] { "Zonen-Cooldown (Sekunden):", "Zone Cooldown (seconds):", "Cooldown de zona (segundos):", "Délai de zone (secondes) :", "Cooldown de zona (segundos):", "Bölge Bekleme Süresi (saniye):", "Zone-cooldown (seconden):", "Cooldown strefy (sekundy):" },
        ["t1_thresh_cd"] = new[] { "Threshold-Cooldown (Sekunden):", "Threshold Cooldown (seconds):", "Cooldown de umbral (segundos):", "Délai de seuil (secondes) :", "Cooldown de limite (segundos):", "Eşik Bekleme Süresi (saniye):", "Drempel-cooldown (seconden):", "Cooldown progu (sekundy):" },
        ["t1_actions_title"] = new[] { "🔗 FOLGE-ACTIONS & GLOBAL-VARIABLEN", "🔗 FOLLOW-UP ACTIONS & GLOBAL VARIABLES", "🔗 ACCIONES Y VARIABLES GLOBALES", "🔗 ACTIONS & VARIABLES GLOBALES", "🔗 AÇÕES E VARIÁVEIS GLOBAIS", "🔗 EYLEMLER VE GENEL DEĞİŞKENLER", "🔗 VERVOLGACTIES & GLOBALE VARIABELEN", "🔗 AKCJE I ZMIENNE GLOBALNE" },
        ["t1_sim_title"] = new[] { "🧪 LIVE-SIMULATOR & MONITOR-STEUERUNG", "🧪 LIVE SIMULATOR & MONITOR CONTROLS", "🧪 SIMULADOR EN VIVO Y CONTROL DEL MONITOR", "🧪 SIMULATEUR EN DIRECT & CONTRÔLE MONITEUR", "🧪 SIMULADOR AO VIVO E CONTROLE DO MONITOR", "🧪 CANLI SİMÜLATÖR VE MONİTÖR KONTROLÜ", "🧪 LIVE-SIMULATOR & MONITORBEDIENING", "🧪 SYMULATOR NA ŻYWO I STEROWANIE MONITOREM" },
        ["t1_btn_startmon"] = new[] { "▶ Monitor starten", "▶ Start Monitor", "▶ Iniciar monitor", "▶ Démarrer le moniteur", "▶ Iniciar monitor", "▶ Monitörü Başlat", "▶ Monitor starten", "▶ Uruchom monitor" },
        ["t1_btn_stopmon"] = new[] { "■ Monitor stoppen", "■ Stop Monitor", "■ Detener monitor", "■ Arrêter le moniteur", "■ Parar monitor", "■ Monitörü Durdur", "■ Monitor stoppen", "■ Zatrzymaj monitor" },
        ["t1_btn_simsend"] = new[] { "🚀 Test-BPM an Streamer.bot & Overlay senden", "🚀 Send Test BPM to Streamer.bot & Overlay", "🚀 Enviar BPM de prueba a Streamer.bot y Overlay", "🚀 Envoyer BPM de test à Streamer.bot & Overlay", "🚀 Enviar BPM de teste ao Streamer.bot e Overlay", "🚀 Test BPM'ini Streamer.bot ve Overlay'e Gönder", "🚀 Test-BPM naar Streamer.bot & Overlay sturen", "🚀 Wyślij testowe BPM do Streamer.bot i Overlay" },
        ["var_list_title"] = new[] { "🔧 LIVE GLOBAL-VARIABLEN EDITOR", "🔧 LIVE GLOBAL VARIABLES EDITOR", "🔧 EDITOR DE VARIABLES GLOBALES EN VIVO", "🔧 ÉDITEUR DE VARIABLES GLOBALES EN DIRECT", "🔧 EDITOR DE VARIÁVEIS GLOBAIS AO VIVO", "🔧 CANLI GENEL DEĞİŞKEN DÜZENLEYİCİ", "🔧 LIVE GLOBALE VARIABELEN EDITOR", "🔧 EDYTOR ZMIENNYCH GLOBALNYCH NA ŻYWO" },
        ["var_btn_apply"] = new[] { "💾 Wert setzen", "💾 Set Value", "💾 Aplicar valor", "💾 Définir valeur", "💾 Definir valor", "💾 Değeri Ayarla", "💾 Waarde instellen", "💾 Ustaw wartość" },
        ["var_btn_reload"] = new[] { "🔄 Live laden", "🔄 Reload Live", "🔄 Recargar", "🔄 Recharger", "🔄 Recarregar", "🔄 Yenile", "🔄 Herladen", "🔄 Odśwież" },
        ["lang_lbl"] = new[] { "🌐 Aktive Sprache:", "🌐 Active Language:", "🌐 Idioma activo:", "🌐 Langue active :", "🌐 Idioma ativo:", "🌐 Aktif Dil:", "🌐 Actieve taal:", "🌐 Aktywny język:" },
        ["lang_btn_tpl"] = new[] { "📋 Vorlage in Custom übernehmen", "📋 Copy Template to Custom", "📋 Copiar plantilla a Custom", "📋 Copier modèle vers Custom", "📋 Copiar modelo para Custom", "📋 Şablonu Özele Kopyala", "📋 Sjabloon naar Custom kopiëren", "📋 Kopiuj szablon do Custom" },
        ["lang_btn_reset"] = new[] { "↺ Texte zurücksetzen", "↺ Reset Texts", "↺ Restablecer textos", "↺ Réinitialiser textes", "↺ Redefinir textos", "↺ Metinleri Sıfırla", "↺ Teksten resetten", "↺ Resetuj teksty" },
        ["lang_keys_title"] = new[] { "📝 NACHRICHTEN-SCHLÜSSEL (8)", "📝 MESSAGE KEYS (8)", "📝 CLAVES DE MENSAJE (8)", "📝 CLÉS DE MESSAGE (8)", "📝 CHAVES DE MENSAGEM (8)", "📝 MESAJ ANAHTARLARI (8)", "📝 BERICHTSLEUTELS (8)", "📝 KLUCZE WIADOMOŚCI (8)" },
        ["lang_edit_prefix"] = new[] { "Text bearbeiten: ", "Edit text: ", "Editar texto: ", "Modifier le texte : ", "Editar texto: ", "Metni düzenle: ", "Tekst bewerken: ", "Edytuj tekst: " },
        ["lang_placeholders_hint"] = new[] { "Platzhalter per Klick einfügen:", "Click placeholder to insert:", "Haz clic en un marcador para insertar:", "Cliquez pour insérer une variable :", "Clique para inserir um marcador:", "Eklemek için yer tutucuya tıklayın:", "Klik om tijdelijke aanduiding in te voegen:", "Kliknij znacznik, aby wstawić:" },
        ["lang_preview_title"] = new[] { "💬 LIVE-CHAT-VORSCHAU", "💬 LIVE CHAT PREVIEW", "💬 VISTA PREVIA DEL CHAT", "💬 APERÇU DU CHAT EN DIRECT", "💬 PRÉVIA DO CHAT AO VIVO", "💬 CANLI SOHBET ÖNİZLEMESİ", "💬 LIVE CHATVOORBEELD", "💬 PODGLĄD CZATU NA ŻYWO" },
        ["upd_chan_title"] = new[] { "📡 UPDATE-KANAL & AUTOMATIK", "📡 UPDATE CHANNEL & AUTOMATION", "📡 CANAL DE ACTUALIZACIÓN Y AUTOMATIZACIÓN", "📡 CANAL DE MISE À JOUR & AUTOMATISATION", "📡 CANAL DE ATUALIZAÇÃO E AUTOMAÇÃO", "📡 GÜNCELLEME KANALI VE OTOMASYON", "📡 UPDATEKANAAL & AUTOMATISERING", "📡 KANAŁ AKTUALIZACJI I AUTOMATYZACJA" },
        ["upd_stable_radio"] = new[] { "📦 Stable (Offizielle GitHub-Releases)", "📦 Stable (Official GitHub Releases)", "📦 Stable (Lanzamientos oficiales)", "📦 Stable (Releases GitHub officielles)", "📦 Stable (Releases oficiais do GitHub)", "📦 Stable (Resmi GitHub Sürümleri)", "📦 Stable (Officiële GitHub Releases)", "📦 Stable (Oficjalne wydania GitHub)" },
        ["upd_stable_hint"] = new[] { "Empfohlen für Produktiv-Streams — stabile Releases von main.", "Recommended for production streams — stable releases from main.", "Recomendado para streams en vivo — versiones estables de main.", "Recommandé pour les streams — versions stables depuis main.", "Recomendado para lives — versões estáveis do branch main.", "Canlı yayınlar için önerilir — main dalından kararlı sürümler.", "Aanbevolen voor streams — stabiele releases van main.", "Zalecane do transmisji — stabilne wydania z main." },
        ["upd_dev_radio"] = new[] { "🧪 Dev / Beta (dev-Branch — Vorab-Tests)", "🧪 Dev / Beta (dev branch — pre-release)", "🧪 Dev / Beta (rama dev — pruebas)", "🧪 Dev / Bêta (branche dev — préversion)", "🧪 Dev / Beta (branch dev — testes)", "🧪 Dev / Beta (dev dalı — ön sürüm)", "🧪 Dev / Beta (dev-branch — voorproef)", "🧪 Dev / Beta (gałąź dev — testy)" },
        ["upd_dev_hint"] = new[] { "Neueste Features & Fixes direkt vom dev-Branch inkl. Rollback.", "Latest features & fixes directly from dev branch incl. rollback.", "Últimas funciones y correcciones desde dev con rollback.", "Dernières nouveautés et correctifs depuis dev avec rollback.", "Últimos recursos e correções do branch dev com rollback.", "Geri alma dahil doğrudan dev dalından en yeni özellikler.", "Nieuwste functies & fixes direct van dev-branch incl. rollback.", "Najnowsze funkcje i poprawki z gałęzi dev z możliwością cofnięcia." },
        ["upd_auto_chk"] = new[] { "Automatisch auf Updates prüfen (alle 24h)", "Automatically check for updates (every 24h)", "Comprobar actualizaciones automáticamente (cada 24h)", "Vérifier automatiquement les mises à jour (toutes les 24h)", "Verificar atualizações automaticamente (a cada 24h)", "Güncellemeleri otomatik kontrol et (her 24 saatte)", "Automatisch controleren op updates (elke 24u)", "Automatycznie sprawdzaj aktualizacje (co 24h)" },
        ["upd_notify_chk"] = new[] { "Bei neuem Update im Twitch-Chat benachrichtigen", "Notify in Twitch chat when an update is available", "Notificar en el chat de Twitch si hay actualización", "Notifier dans le chat Twitch en cas de mise à jour", "Notificar no chat da Twitch quando houver atualização", "Yeni güncellemede Twitch sohbetinde bildir", "Melden in Twitch-chat bij een nieuwe update", "Powiadamiaj na czacie Twitch o nowej aktualizacji" },
        ["upd_tok_title"] = new[] { "🔑 GITHUB-TOKEN (OPTIONAL, DPAPI-VERSCHLÜSSELT)", "🔑 GITHUB TOKEN (OPTIONAL, DPAPI-ENCRYPTED)", "🔑 TOKEN DE GITHUB (OPCIONAL, CIFRADO DPAPI)", "🔑 JETON GITHUB (OPTIONNEL, CHIFFRÉ DPAPI)", "🔑 TOKEN GITHUB (OPCIONAL, CRIPTOGRAFADO DPAPI)", "🔑 GITHUB TOKENİ (İSTEĞE BAĞLI, DPAPI ŞİFRELİ)", "🔑 GITHUB-TOKEN (OPTIONEEL, DPAPI-VERSLEUTELD)", "🔑 TOKEN GITHUB (OPCJONALNY, SZYFROWANY DPAPI)" },
        ["upd_tok_save"] = new[] { "🔒 Token verschlüsselt speichern", "🔒 Save Encrypted Token", "🔒 Guardar token cifrado", "🔒 Enregistrer le jeton chiffré", "🔒 Salvar token criptografado", "🔒 Şifreli Tokeni Kaydet", "🔒 Token versleuteld opslaan", "🔒 Zapisz zaszyfrowany token" },
        ["upd_tok_clear"] = new[] { "🗑️ Entfernen", "🗑️ Remove", "🗑️ Eliminar", "🗑️ Supprimer", "🗑️ Remover", "🗑️ Kaldır", "🗑️ Verwijderen", "🗑️ Usuń" },
        ["upd_tok_ok"] = new[] { "Status: ✅ Token konfiguriert (DPAPI / Env)", "Status: ✅ Token configured (DPAPI / Env)", "Estado: ✅ Token configurado (DPAPI / Env)", "Statut : ✅ Jeton configuré (DPAPI / Env)", "Status: ✅ Token configurado (DPAPI / Env)", "Durum: ✅ Token yapılandırıldı (DPAPI / Env)", "Status: ✅ Token geconfigureerd (DPAPI / Env)", "Status: ✅ Token skonfigurowany (DPAPI / Env)" },
        ["upd_tok_none"] = new[] { "Status: Kein Token gesetzt (nur für private Repos nötig)", "Status: No token set (only needed for private repos)", "Estado: Sin token (solo para repos privados)", "Statut : Aucun jeton (uniquement dépôts privés)", "Status: Nenhum token (apenas para repos privados)", "Durum: Token yok (yalnızca özel depolar için)", "Status: Geen token ingesteld (alleen voor privé-repo's)", "Status: Brak tokena (tylko dla prywatnych repozytoriów)" },
        ["upd_ctrl_title"] = new[] { "🚀 UPDATE-STEUERUNG", "🚀 UPDATE CONTROLS", "🚀 CONTROL DE ACTUALIZACIONES", "🚀 CONTRÔLE DES MISES À JOUR", "🚀 CONTROLE DE ATUALIZAÇÕES", "🚀 GÜNCELLEME KONTROLÜ", "🚀 UPDATEBEHEER", "🚀 STEROWANIE AKTUALIZACJĄ" },
        ["upd_installed_lbl"] = new[] { "Installierte Version:", "Installed Version:", "Versión instalada:", "Version installée :", "Versão instalada:", "Yüklü Sürüm:", "Geïnstalleerde versie:", "Zainstalowana wersja:" },
        ["upd_remote_checking"] = new[] { "Remote-Version: wird geprüft...", "Remote Version: checking...", "Versión remota: comprobando...", "Version distante : vérification...", "Versão remota: verificando...", "Uzak Sürüm: kontrol ediliyor...", "Remote versie: controleren...", "Wersja zdalna: sprawdzanie..." },
        ["upd_status_checking"] = new[] { "Automatischer Abgleich mit GitHub läuft...", "Syncing with GitHub...", "Sincronizando con GitHub...", "Synchronisation avec GitHub...", "Sincronizando com o GitHub...", "GitHub ile eşitleniyor...", "Synchroniseren met GitHub...", "Synchronizacja z GitHub..." },
        ["upd_remote_unknown"] = new[] { "Remote-Version: unbekannt", "Remote Version: unknown", "Versión remota: desconocida", "Version distante : inconnue", "Versão remota: desconhecida", "Uzak Sürüm: bilinmiyor", "Remote versie: onbekend", "Wersja zdalna: nieznana" },
        ["upd_remote_fmt"] = new[] { "Remote-Version: {0}", "Remote Version: {0}", "Versión remota: {0}", "Version distante : {0}", "Versão remota: {0}", "Uzak Sürüm: {0}", "Remote versie: {0}", "Wersja zdalna: {0}" },
        ["upd_status_outdated"] = new[] { "Update verfügbar!", "Update available!", "¡Actualización disponible!", "Mise à jour disponible !", "Atualização disponível!", "Güncelleme mevcut!", "Update beschikbaar!", "Dostępna aktualizacja!" },
        ["upd_status_ok"] = new[] { "Aktuell — keine Aktion erforderlich.", "Up to date — no action required.", "Actualizado — no se requiere acción.", "À jour — aucune action requise.", "Atualizado — nenhuma ação necessária.", "Güncel — işlem gerekmiyor.", "Up-to-date — geen actie vereist.", "Aktualna — brak wymaganych działań." },
        ["upd_btn_check"] = new[] { "🔍 Jetzt auf Updates prüfen", "🔍 Check for Updates Now", "🔍 Comprobar actualizaciones ahora", "🔍 Vérifier les mises à jour", "🔍 Verificar atualizações agora", "🔍 Şimdi Güncellemeleri Kontrol Et", "🔍 Nu op updates controleren", "🔍 Sprawdź aktualizacje teraz" },
        ["upd_btn_dl"] = new[] { "⬇️ Update herunterladen (update.sb)", "⬇️ Download Update (update.sb)", "⬇️ Descargar actualización (update.sb)", "⬇️ Télécharger la mise à jour (update.sb)", "⬇️ Baixar atualização (update.sb)", "⬇️ Güncellemeyi İndir (update.sb)", "⬇️ Update downloaden (update.sb)", "⬇️ Pobierz aktualizację (update.sb)" },
        ["upd_btn_rb"] = new[] { "⏪ Rollback auf letztes Stable-Release", "⏪ Rollback to Latest Stable Release", "⏪ Volver a la última versión Stable", "⏪ Revenir à la dernière version Stable", "⏪ Reverter para a última Stable", "⏪ Son Kararlı Sürüme Geri Dön", "⏪ Terugzetten naar laatste Stable", "⏪ Przywróć ostatnią wersję Stable" },
        ["upd_btn_open"] = new[] { "📂 Update-Ordner öffnen", "📂 Open Updates Folder", "📂 Abrir carpeta de actualizaciones", "📂 Ouvrir le dossier des mises à jour", "📂 Abrir pasta de atualizações", "📂 Güncelleme Klasörünü Aç", "📂 Updatemap openen", "📂 Otwórz folder aktualizacji" },
        ["upd_dl_ready_title"] = new[] { "Update bereit", "Update Ready", "Actualización lista", "Mise à jour prête", "Atualização pronta", "Güncelleme Hazır", "Update gereed", "Aktualizacja gotowa" },
        ["upd_dl_ready_msg"] = new[] { "Update gespeichert & kopiert!\nStreamer.bot: Import → Strg+V → Overwrite Existing → Import.\nDas Fenster schließt jetzt automatisch.", "Update saved & copied!\nStreamer.bot: Import → Ctrl+V → Overwrite Existing → Import.\nThis window will now close automatically.", "¡Actualización guardada y copiada!\nStreamer.bot: Import → Ctrl+V → Overwrite Existing → Import.\nLa ventana se cerrará automáticamente.", "Mise à jour enregistrée et copiée !\nStreamer.bot : Import → Ctrl+V → Overwrite Existing → Import.\nLa fenêtre va se fermer automatiquement.", "Atualização salva e copiada!\nStreamer.bot: Import → Ctrl+V → Overwrite Existing → Import.\nEsta janela será fechada automaticamente.", "Güncelleme kaydedildi ve kopyalandı!\nStreamer.bot: Import → Ctrl+V → Overwrite Existing → Import.\nPencere şimdi otomatik olarak kapanacak.", "Update opgeslagen en gekopieerd!\nStreamer.bot: Import → Ctrl+V → Overwrite Existing → Import.\nDit venster sluit nu automatisch.", "Aktualizacja zapisana i skopiowana!\nStreamer.bot: Import → Ctrl+V → Overwrite Existing → Import.\nOkno zamknie się automatycznie." },
        ["sys_live_title"] = new[] { "📡 LIVE-STATUS & WARTUNG", "📡 LIVE STATUS & MAINTENANCE", "📡 ESTADO EN VIVO Y MANTENIMIENTO", "📡 STATUT EN DIRECT & MAINTENANCE", "📡 STATUS AO VIVO E MANUTENÇÃO", "📡 CANLI DURUM VE BAKIM", "📡 LIVE STATUS & ONDERHOUD", "📡 STATUS NA ŻYWO I KONSERWACJA" },
        ["sys_badge_ready"] = new[] { "BEREIT", "READY", "LISTO", "PRÊT", "PRONTO", "HAZIR", "GEREED", "GOTOWE" },
        ["sys_btn_reload"] = new[] { "🔄 settings.json von Disk neu laden", "🔄 Reload settings.json from Disk", "🔄 Recargar settings.json del disco", "🔄 Recharger settings.json du disque", "🔄 Recarregar settings.json do disco", "🔄 settings.json Dosyasını Yeniden Yükle", "🔄 settings.json opnieuw laden van schijf", "🔄 Przeładuj settings.json z dysku" },
        ["sys_btn_github"] = new[] { "🌐 GitHub-Repository öffnen", "🌐 Open GitHub Repository", "🌐 Abrir repositorio en GitHub", "🌐 Ouvrir le dépôt GitHub", "🌐 Abrir repositório no GitHub", "🌐 GitHub Deposunu Aç", "🌐 GitHub-repository openen", "🌐 Otwórz repozytorium GitHub" },
        ["sys_diag_title"] = new[] { "🛠️ DIAGNOSE, DEBUG & ABLAGE", "🛠️ DIAGNOSTICS, DEBUG & STORAGE", "🛠️ DIAGNÓSTICO, DEBUG Y ALMACENAMIENTO", "🛠️ DIAGNOSTIC, DEBUG & STOCKAGE", "🛠️ DIAGNÓSTICO, DEBUG E ARMAZENAMENTO", "🛠️ TANILAMA, HATA AYIKLAMA VE DEPOLAMA", "🛠️ DIAGNOSE, DEBUG & OPSLAG", "🛠️ DIAGNOSTYKA, DEBUG I PLIKI" },
        ["sys_debug_chk"] = new[] { "Erweitertes Debug-Logging im Streamer.bot-Log aktivieren", "Enable verbose debug logging in Streamer.bot log", "Activar registro de depuración detallado en Streamer.bot", "Activer les logs de débogage détaillés dans Streamer.bot", "Ativar log de depuração detalhado no Streamer.bot", "Streamer.bot günlüğünde ayrıntılı hata ayıklamayı etkinleştir", "Uitgebreide debug-logging in Streamer.bot-log inschakelen", "Włącz szczegółowe logowanie debugowania w Streamer.bot" },
        ["sys_btn_plugin_dir"] = new[] { "📂 Plugin-Ordner", "📂 Plugin Folder", "📂 Carpeta Plugin", "📂 Dossier Plugin", "📂 Pasta do Plugin", "📂 Eklenti Klasörü", "📂 Pluginmap", "📂 Folder wtyczki" },
        ["sys_btn_data_dir"] = new[] { "📁 Data-Ordner", "📁 Data Folder", "📁 Carpeta Data", "📁 Dossier Data", "📁 Pasta Data", "📁 Veri Klasörü", "📁 Datamap", "📁 Folder Data" },
        ["sys_btn_backups_dir"] = new[] { "🗂️ Backups-Ordner", "🗂️ Backups Folder", "🗂️ Carpeta Backups", "🗂️ Dossier Backups", "🗂️ Pasta Backups", "🗂️ Yedekler Klasörü", "🗂️ Back-upmap", "🗂️ Folder kopii" },
        ["sys_btn_migrate"] = new[] { "📋 Legacy-Migration", "📋 Legacy Migration", "📋 Migración Legacy", "📋 Migration Legacy", "📋 Migração Legacy", "📋 Eski Veri Aktarımı", "📋 Legacy-migratie", "📋 Migracja Legacy" },
        ["sys_mig_done"] = new[] { "Legacy-Prüfung abgeschlossen.", "Legacy migration check completed.", "Comprobación de migración legacy completada.", "Vérification de migration legacy terminée.", "Verificação de migração legada concluída.", "Eski veri aktarım kontrolü tamamlandı.", "Legacy-migratiecontrole voltooid.", "Sprawdzanie migracji legacy zakończone." },
        ["chg_title"] = new[] { "📜 LETZTE FIXES & ÄNDERUNGEN (GITHUB)", "📜 LATEST FIXES & CHANGES (GITHUB)", "📜 ÚLTIMOS CAMBIOS Y CORRECCIONES (GITHUB)", "📜 DERNIERS CORRECTIFS & CHANGEMENTS (GITHUB)", "📜 ÚLTIMAS CORREÇÕES E ALTERAÇÕES (GITHUB)", "📜 SON DÜZELTMELER VE DEĞİŞİKLİKLER (GITHUB)", "📜 LAATSTE FIXES & WIJZIGINGEN (GITHUB)", "📜 OSTATNIE POPRAWKI I ZMIANY (GITHUB)" },
        ["chg_btn_dev"] = new[] { "🧪 Dev-Commits", "🧪 Dev Commits", "🧪 Commits Dev", "🧪 Commits Dev", "🧪 Commits Dev", "🧪 Dev Commitleri", "🧪 Dev-commits", "🧪 Commity Dev" },
        ["chg_btn_stable"] = new[] { "📦 Releases", "📦 Releases", "📦 Releases", "📦 Releases", "📦 Releases", "📦 Sürümler", "📦 Releases", "📦 Wydania" },
        ["chg_btn_refresh"] = new[] { "🔄 Aktualisieren", "🔄 Refresh", "🔄 Actualizar", "🔄 Actualiser", "🔄 Atualizar", "🔄 Yenile", "🔄 Vernieuwen", "🔄 Odśwież" },
        ["chg_btn_github"] = new[] { "🌐 Auf GitHub öffnen", "🌐 Open on GitHub", "🌐 Abrir en GitHub", "🌐 Ouvrir sur GitHub", "🌐 Abrir no GitHub", "🌐 GitHub'da Aç", "🌐 Openen op GitHub", "🌐 Otwórz na GitHub" },
        ["chg_loading"] = new[] { "Lade {0} von GitHub...", "Loading {0} from GitHub...", "Cargando {0} desde GitHub...", "Chargement de {0} depuis GitHub...", "Carregando {0} do GitHub...", "GitHub'dan {0} yükleniyor...", "{0} laden van GitHub...", "Ładowanie {0} z GitHub..." },
        ["chg_loaded"] = new[] { "{0} Einträge geladen ({1}).", "{0} entries loaded ({1}).", "{0} entradas cargadas ({1}).", "{0} entrées chargées ({1}).", "{0} entradas carregadas ({1}).", "{0} kayıt yüklendi ({1}).", "{0} items geladen ({1}).", "Załadowano {0} wpisów ({1})." },
        ["chg_empty"] = new[] { "Keine Einträge gefunden.", "No entries found.", "No se encontraron entradas.", "Aucune entrée trouvée.", "Nenhuma entrada encontrada.", "Kayıt bulunamadı.", "Geen items gevonden.", "Brak wpisów." },
        ["status_ready"] = new[] { "Bereit  •  {0}", "Ready  •  {0}", "Listo  •  {0}", "Prêt  •  {0}", "Pronto  •  {0}", "Hazır  •  {0}", "Gereed  •  {0}", "Gotowe  •  {0}" },
        ["status_saved"] = new[] { "Gespeichert  •  {0}", "Saved  •  {0}", "Guardado  •  {0}", "Enregistré  •  {0}", "Salvo  •  {0}", "Kaydedildi  •  {0}", "Opgeslagen  •  {0}", "Zapisano  •  {0}" }
    };

    protected string UiText(string key, string lang)
    {
        if (string.IsNullOrEmpty(key)) return "";
        int idx = GetGuiLangIndex(ResolveGuiLanguage(lang));
        string[] row;
        if (GuiTexts.TryGetValue(key, out row) && row != null)
        {
            if (idx >= 0 && idx < row.Length && !string.IsNullOrEmpty(row[idx])) return row[idx];
            if (row.Length > 1 && !string.IsNullOrEmpty(row[1])) return row[1];
            if (row.Length > 0 && !string.IsNullOrEmpty(row[0])) return row[0];
        }
        return key;
    }

    protected string UiTextFmt(string key, string lang, params object[] args)
    {
        string tpl = UiText(key, lang);
        if (args == null || args.Length == 0) return tpl;
        try { return string.Format(CultureInfo.InvariantCulture, tpl, args); }
        catch { return tpl; }
    }

    private void ApplyGuiLanguageToTree(DependencyObject root, string uiLang)
    {
        if (root == null) return;
        FrameworkElement fe = root as FrameworkElement;
        if (fe != null && fe.Tag is string tagStr && tagStr.StartsWith("i18n:", StringComparison.Ordinal))
        {
            string spec = tagStr.Substring(5);
            string textKey = spec;
            string tipKey = null;
            int sep = spec.IndexOf("|tip:", StringComparison.Ordinal);
            if (sep >= 0)
            {
                textKey = spec.Substring(0, sep);
                tipKey = spec.Substring(sep + 5);
            }
            if (!string.IsNullOrEmpty(textKey))
            {
                string localized = UiText(textKey, uiLang);
                TextBlock tb = fe as TextBlock;
                if (tb != null) tb.Text = localized;
                else
                {
                    ContentControl cc = fe as ContentControl;
                    if (cc != null) cc.Content = localized;
                }
            }
            if (!string.IsNullOrEmpty(tipKey))
                fe.ToolTip = UiText(tipKey, uiLang);
        }

        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            DependencyObject dep = child as DependencyObject;
            if (dep != null)
                ApplyGuiLanguageToTree(dep, uiLang);
        }
    }

    private string GetLanguage()
    {
        string argLang = GetArgString("hrLanguage");
        if (!string.IsNullOrEmpty(argLang))
        {
            string norm = NormalizeLanguage(argLang);
            SetVar(VarLanguage, norm);
            return norm;
        }
        if (HasSettingsFile())
        {
            PluginSettings s = LoadSettings();
            if (s != null && !string.IsNullOrEmpty(s.Language))
                return NormalizeLanguage(s.Language);
        }
        string gLang = GetGlobalStringRaw(VarLanguage);
        return !string.IsNullOrEmpty(gLang) ? NormalizeLanguage(gLang) : DetectSystemLanguage();
    }

    private string NormalizeLanguage(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return DetectSystemLanguage();
        string s = raw.Trim().ToLowerInvariant().Replace("_", "-");
        switch (s)
        {
            case "custom": case "eigen": return "custom";
            case "de": case "german": case "deutsch": return "de";
            case "en": case "english": return "en";
            case "es": case "spanish": return "es";
            case "fr": case "french": return "fr";
            case "pt": case "pt-br": case "ptbr": return "pt-br";
            case "tr": case "turkish": return "tr";
            case "nl": case "dutch": return "nl";
            case "pl": case "polish": return "pl";
            default: return "en";
        }
    }

    private string Msg(string key, string lang)
    {
        string norm = NormalizeLanguage(lang);
        if (norm == "custom")
        {
            if (HasSettingsFile())
            {
                PluginSettings s = LoadSettings();
                if (s != null && s.CustomMessages != null && s.CustomMessages.TryGetValue(key, out string val) && !string.IsNullOrEmpty(val))
                    return val;
            }
            return GetBuiltInMessage(key, "en");
        }
        return GetBuiltInMessage(key, norm);
    }

    private string GetBuiltInMessage(string key, string lang)
    {
        switch (lang)
        {
            case "en": return GetMessagesEn(key);
            case "es": return GetMessagesEs(key);
            case "fr": return GetMessagesFr(key);
            case "pt-br": return GetMessagesPtBr(key);
            case "tr": return GetMessagesTr(key);
            case "nl": return GetMessagesNl(key);
            case "pl": return GetMessagesPl(key);
            default: return GetMessagesDe(key);
        }
    }

    private string GetMessagesDe(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 Heart Rate-Update verfügbar! Aktuell: v%currentVersion% → Neu: v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate ist auf dem neuesten Stand (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Update-Prüfung fehlgeschlagen (aktuell: v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, nur der Broadcaster darf den Update-Check ausführen!";
            case "hrMsgUpdateDownloadSuccess": return "📦 Update v%latestVersion% gespeichert (%filePath%) & in die Zwischenablage kopiert! Streamer.bot: Import → Strg+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 Update v%latestVersion% gespeichert unter: %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ Download von Update v%latestVersion% fehlgeschlagen.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, nur der Broadcaster darf das Update herunterladen!";
            default: return "";
        }
    }

    private string GetMessagesEn(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 Heart Rate update available! Current: v%currentVersion% → Latest: v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate is up to date (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Update check failed (current: v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, only the broadcaster can run the update check!";
            case "hrMsgUpdateDownloadSuccess": return "📦 Update v%latestVersion% saved (%filePath%) & copied to clipboard! Streamer.bot: Import → Ctrl+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 Update v%latestVersion% saved to: %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ Failed to download update v%latestVersion%.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, only the broadcaster can download updates!";
            default: return GetMessagesDe(key);
        }
    }

    private string GetMessagesEs(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 ¡Actualización de Heart Rate disponible! Actual: v%currentVersion% → Nueva: v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate está actualizado (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Error al comprobar actualizaciones (actual: v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, ¡solo el broadcaster puede comprobar actualizaciones!";
            case "hrMsgUpdateDownloadSuccess": return "📦 ¡Actualización v%latestVersion% guardada (%filePath%) y copiada al portapapeles! Streamer.bot: Import → Ctrl+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 Actualización v%latestVersion% guardada en: %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ Error al descargar la actualización v%latestVersion%.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, ¡solo el broadcaster puede descargar actualizaciones!";
            default: return GetMessagesEn(key);
        }
    }

    private string GetMessagesFr(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 Mise à jour Heart Rate disponible ! Actuelle : v%currentVersion% → Nouvelle : v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate est à jour (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Échec de la vérification de mise à jour (actuelle : v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, seul le broadcaster peut vérifier les mises à jour !";
            case "hrMsgUpdateDownloadSuccess": return "📦 Mise à jour v%latestVersion% enregistrée (%filePath%) et copiée ! Streamer.bot : Import → Ctrl+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 Mise à jour v%latestVersion% enregistrée dans : %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ Échec du téléchargement de la mise à jour v%latestVersion%.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, seul le broadcaster peut télécharger les mises à jour !";
            default: return GetMessagesEn(key);
        }
    }

    private string GetMessagesPtBr(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 Atualização de Heart Rate disponível! Atual: v%currentVersion% → Nova: v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate está atualizado (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Falha ao verificar atualizações (atual: v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, apenas o broadcaster pode verificar atualizações!";
            case "hrMsgUpdateDownloadSuccess": return "📦 Atualização v%latestVersion% salva (%filePath%) e copiada! Streamer.bot: Import → Ctrl+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 Atualização v%latestVersion% salva em: %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ Falha ao baixar a atualização v%latestVersion%.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, apenas o broadcaster pode baixar atualizações!";
            default: return GetMessagesEn(key);
        }
    }

    private string GetMessagesTr(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 Heart Rate güncellemesi mevcut! Mevcut: v%currentVersion% → Yeni: v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate güncel (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Güncelleme kontrolü başarısız (mevcut: v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, güncelleme kontrolünü sadece yayıncı çalıştırabilir!";
            case "hrMsgUpdateDownloadSuccess": return "📦 v%latestVersion% güncellemesi kaydedildi (%filePath%) ve panoya kopyalandı! Streamer.bot: Import → Ctrl+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 v%latestVersion% güncellemesi şuraya kaydedildi: %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ v%latestVersion% güncellemesi indirilemedi.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, güncellemeleri sadece yayıncı indirebilir!";
            default: return GetMessagesEn(key);
        }
    }

    private string GetMessagesNl(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 Heart Rate-update beschikbaar! Huidig: v%currentVersion% → Nieuw: v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate is up-to-date (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Update-controle mislukt (huidig: v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, alleen de broadcaster mag op updates controleren!";
            case "hrMsgUpdateDownloadSuccess": return "📦 Update v%latestVersion% opgeslagen (%filePath%) & gekopieerd! Streamer.bot: Import → Ctrl+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 Update v%latestVersion% opgeslagen in: %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ Downloaden van update v%latestVersion% mislukt.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, alleen de broadcaster mag updates downloaden!";
            default: return GetMessagesEn(key);
        }
    }

    private string GetMessagesPl(string key)
    {
        switch (key)
        {
            case "hrMsgUpdateAvailable": return "🔔 Dostępna aktualizacja Heart Rate! Obecna: v%currentVersion% → Nowa: v%latestVersion% | %url%";
            case "hrMsgUpdateUpToDate": return "✅ Heart Rate jest aktualny (v%currentVersion%).";
            case "hrMsgUpdateCheckFailed": return "⚠️ Sprawdzanie aktualizacji nie powiodło się (obecna: v%currentVersion%).";
            case "hrMsgUpdateDenied": return "❌ %user%, tylko streamer może sprawdzać aktualizacje!";
            case "hrMsgUpdateDownloadSuccess": return "📦 Aktualizacja v%latestVersion% zapisana (%filePath%) i skopiowana! Streamer.bot: Import → Ctrl+V → Import.";
            case "hrMsgUpdateDownloadFileOnly": return "📦 Aktualizacja v%latestVersion% zapisana w: %filePath%";
            case "hrMsgUpdateDownloadFailed": return "❌ Pobieranie aktualizacji v%latestVersion% nie powiodło się.";
            case "hrMsgUpdateDownloadDenied": return "❌ %user%, tylko streamer może pobierać aktualizacje!";
            default: return GetMessagesEn(key);
        }
    }

    // =========================================================================
    // 7. DUAL-CHANNEL GITHUB UPDATER (!hrUpdate / !hrGetUpdate)
    // =========================================================================
    public bool CheckForUpdate()
    {
        try
        {
            EnsurePluginDirectoryAndReadmeLink();
            PluginSettings settings = LoadSettings();
            string lang = GetLanguage();
            if (!settings.CheckForUpdates) return true;
            RunUpdateCheck(lang, false, null);
        }
        catch (Exception ex) { CPH.LogError(LogTag + " CheckForUpdate: " + SanitizeLogText(ex.Message)); }
        return true;
    }

    public bool CheckUpdateManual()
    {
        try
        {
            string lang = GetLanguage();
            if (!HasBroadcasterPermission(out string userName))
            {
                SafeSendMessage(Msg("hrMsgUpdateDenied", lang).Replace("%user%", SanitizeUserName(userName)));
                return true;
            }
            if (IsManualUpdateRateLimited()) return true;
            SetVar(VarLastManualUpdateIso, GetUtcNow().ToString("o", CultureInfo.InvariantCulture));
            ParseUpdateDownloadFlags(GetArgString("rawInput"), out bool _, out bool _, out string chanOverride);
            RunUpdateCheck(lang, true, chanOverride);
        }
        catch (Exception ex) { CPH.LogError(LogTag + " CheckUpdateManual: " + SanitizeLogText(ex.Message)); }
        return true;
    }

    public bool DownloadUpdate()
    {
        try
        {
            string lang = GetLanguage();
            if (!HasBroadcasterPermission(out string userName))
            {
                SafeSendMessage(Msg("hrMsgUpdateDownloadDenied", lang).Replace("%user%", SanitizeUserName(userName)));
                return true;
            }
            if (IsManualUpdateRateLimited()) return true;
            SetVar(VarLastManualUpdateIso, GetUtcNow().ToString("o", CultureInfo.InvariantCulture));
            ParseUpdateDownloadFlags(GetArgString("rawInput"), out bool forceDl, out bool fullImp, out string chanOverride);
            bool allowDowngrade = string.Equals(chanOverride, "stable", StringComparison.OrdinalIgnoreCase);
            UpdateDownloadResult dl = ExecuteUpdateDownload(forceDl, fullImp, chanOverride, allowDowngrade);
            if (dl.UpToDate)
                SafeSendMessage(Msg("hrMsgUpdateUpToDate", lang).Replace("%currentVersion%", ScriptVersion));
            else if (!dl.Success)
                SafeSendMessage(Msg("hrMsgUpdateDownloadFailed", lang).Replace("%latestVersion%", dl.DisplayVersion));
            else
            {
                string tpl = dl.CopiedToClipboard ? "hrMsgUpdateDownloadSuccess" : "hrMsgUpdateDownloadFileOnly";
                SafeSendMessage(Msg(tpl, lang)
                    .Replace("%latestVersion%", dl.DisplayVersion)
                    .Replace("%filePath%", FormatChatSafePath(dl.FilePath, false)));
            }
        }
        catch (Exception ex) { CPH.LogError(LogTag + " DownloadUpdate: " + SanitizeLogText(ex.Message)); }
        return true;
    }

    private string NormalizeUpdateChannel(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DefaultUpdateChannel;
        string s = raw.Trim().ToLowerInvariant();
        if (s == "stable" || s == "release" || s == "main") return "stable";
        if (s == "dev" || s == "beta") return "dev";
        return DefaultUpdateChannel;
    }

    private string GetEffectiveUpdateChannel(string channelOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(channelOverride)) return NormalizeUpdateChannel(channelOverride);
        PluginSettings s = LoadSettings();
        return NormalizeUpdateChannel(s.UpdateChannel);
    }

    private void ParseUpdateDownloadFlags(string rawInput, out bool forceDownload, out bool fullImport, out string channelOverride)
    {
        forceDownload = false; fullImport = false; channelOverride = null;
        if (string.IsNullOrWhiteSpace(rawInput)) return;
        string[] parts = rawInput.ToLowerInvariant().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "force") forceDownload = true;
            else if (parts[i] == "full" || parts[i] == "all") fullImport = true;
            else if (parts[i] == "stable" || parts[i] == "dev") channelOverride = parts[i];
        }
    }

    private class UpdateCheckResult
    {
        public bool Success;
        public string Channel = DefaultUpdateChannel;
        public bool UpdateAvailable;
        public string LatestVersion = "";
        public string DisplayVersion = "";
        public string RefForRaw = "";
        public string FolderName = "";
        public string ReleaseUrl = "";
        public string ShortSha = "";
        public string ErrorMessage = "";
    }

    private class UpdateDownloadResult
    {
        public bool Success;
        public bool UpToDate;
        public bool CopiedToClipboard;
        public string Channel = DefaultUpdateChannel;
        public string FilePath = "";
        public string DisplayVersion = "";
        public string ReleaseUrl = "";
        public string ErrorMessage = "";
        public string PayloadContent = "";
    }

    private UpdateCheckResult QueryUpdateInfo(string channelOverride = null)
    {
        string channel = GetEffectiveUpdateChannel(channelOverride);
        var res = new UpdateCheckResult { Channel = channel };
        try
        {
            if (channel == "dev")
            {
                string json = HttpGetBounded(GitHubDevCommitUrl, "api.github.com", "application/vnd.github+json", UpdateCheckTimeoutMs, MaxReleaseJsonBytes);
                if (string.IsNullOrEmpty(json)) { res.ErrorMessage = "Keine Antwort von GitHub (dev)."; return res; }
                JObject obj = JObject.Parse(json);
                string fullSha = obj["sha"] != null ? obj["sha"].ToString().Trim() : "";
                if (!StrictCommitShaRegex.IsMatch(fullSha)) { res.ErrorMessage = "Ungültige Commit-SHA."; return res; }
                string shortSha = fullSha.Substring(0, 7).ToLowerInvariant();
                string installedSha = !string.IsNullOrEmpty(BuiltDevSha) ? BuiltDevSha.Trim().ToLowerInvariant() : GetGlobalStringRaw(VarInstalledDevSha).Trim().ToLowerInvariant();
                if (installedSha.Length > 7) installedSha = installedSha.Substring(0, 7);
                bool updateAvailable = string.IsNullOrEmpty(installedSha) || !string.Equals(installedSha, shortSha, StringComparison.OrdinalIgnoreCase);

                res.Success = true;
                res.UpdateAvailable = updateAvailable;
                res.LatestVersion = "dev-" + shortSha;
                res.DisplayVersion = ScriptVersion + " • Commit " + shortSha + " (DEV)";
                res.RefForRaw = fullSha;
                res.FolderName = "dev-" + shortSha;
                res.ShortSha = shortSha;
                res.ReleaseUrl = GitHubDevBranchUrl;

                SetVar(VarScriptVersion, ScriptVersion);
                SetVar(VarLatestDevSha, shortSha);
                SetVar(VarLatestVersion, "dev-" + shortSha);
                SetVar(VarUpdateAvailable, updateAvailable ? "true" : "false");
                SetVar(VarLastUpdateCheckIso, GetUtcNow().ToString("o", CultureInfo.InvariantCulture));
                return res;
            }
            else
            {
                string json = HttpGetBounded(GitHubLatestReleaseUrl, "api.github.com", "application/vnd.github+json", UpdateCheckTimeoutMs, MaxReleaseJsonBytes);
                if (string.IsNullOrEmpty(json)) { res.ErrorMessage = "Keine Antwort von GitHub Releases."; return res; }
                JObject obj = JObject.Parse(json);
                string tagName = obj["tag_name"] != null ? obj["tag_name"].ToString().Trim() : "";
                string cleanLatest = NormalizeVersionString(tagName);
                if (!StrictTagNameRegex.IsMatch(tagName) || !StrictCleanVersionRegex.IsMatch(cleanLatest))
                {
                    res.ErrorMessage = "Ungültiges Release-Tag.";
                    return res;
                }
                bool updateAvailable = IsNewerVersion(ScriptVersion, tagName);
                res.Success = true;
                res.UpdateAvailable = updateAvailable;
                res.LatestVersion = cleanLatest;
                res.DisplayVersion = "v" + cleanLatest + " (STABLE)";
                res.RefForRaw = tagName;
                res.FolderName = cleanLatest;
                res.ReleaseUrl = ValidateReleaseUrl(obj["html_url"] != null ? obj["html_url"].ToString().Trim() : "");

                SetVar(VarScriptVersion, ScriptVersion);
                SetVar(VarLatestVersion, cleanLatest);
                SetVar(VarUpdateAvailable, updateAvailable ? "true" : "false");
                SetVar(VarLastUpdateCheckIso, GetUtcNow().ToString("o", CultureInfo.InvariantCulture));
                return res;
            }
        }
        catch (Exception ex)
        {
            res.ErrorMessage = SanitizeLogText(ex.Message);
            return res;
        }
    }

    private UpdateDownloadResult ExecuteUpdateDownload(bool forceDownload, bool fullImport, string channelOverride, bool allowDowngrade)
    {
        var dl = new UpdateDownloadResult();
        UpdateCheckResult info = QueryUpdateInfo(channelOverride);
        dl.Channel = info.Channel;
        if (!info.Success) { dl.ErrorMessage = info.ErrorMessage; return dl; }
        dl.DisplayVersion = info.DisplayVersion;
        dl.ReleaseUrl = info.ReleaseUrl;
        if (!info.UpdateAvailable && !forceDownload && !allowDowngrade) { dl.UpToDate = true; return dl; }
        if (!StrictUpdateFolderNameRegex.IsMatch(info.FolderName)) { dl.ErrorMessage = "Unsicherer Ordnername."; return dl; }

        string kind = fullImport ? "import" : "update";
        string rawUrl = string.Format(CultureInfo.InvariantCulture, GitHubRawFileUrlTemplate, Uri.EscapeDataString(info.RefForRaw), kind + ".sb");
        string rawContent = HttpGetBounded(rawUrl, "raw.githubusercontent.com", "text/plain", UpdateDownloadTimeoutMs, MaxImportDownloadBytes);
        if (string.IsNullOrEmpty(rawContent)) { dl.ErrorMessage = "Download fehlgeschlagen."; return dl; }
        string content = rawContent.Trim();
        if (!ValidateStreamerBotImportPayload(content, out string valErr)) { dl.ErrorMessage = valErr; return dl; }

        string fileName = kind + ".sb";
        if (RequireSha256Verification)
        {
            string sumsUrl = string.Format(CultureInfo.InvariantCulture, GitHubRawFileUrlTemplate, Uri.EscapeDataString(info.RefForRaw), Sha256SumsFileName);
            string sums = HttpGetBounded(sumsUrl, "raw.githubusercontent.com", "text/plain", UpdateCheckTimeoutMs, MaxSha256SumsBytes);
            if (!VerifyPayloadSha256(rawContent, fileName, sums, out string shaErr) &&
                !VerifyPayloadSha256(content, fileName, sums, out shaErr))
            {
                dl.ErrorMessage = shaErr;
                return dl;
            }
        }

        EnsurePluginDirectoryAndReadmeLink();
        string versionDir = Path.GetFullPath(GetUpdateVersionDirectory(info.FolderName));
        Directory.CreateDirectory(versionDir);
        string filePath = Path.Combine(versionDir, fileName);
        File.WriteAllText(filePath, content, Encoding.ASCII);

        if (info.Channel == "dev" && !string.IsNullOrEmpty(info.ShortSha))
        {
            SetVar(VarLastDownloadedDevSha, info.ShortSha);
            SetVar(VarInstalledDevSha, info.ShortSha);
            SetVar(VarUpdateAvailable, "false");
        }
        dl.PayloadContent = content;
        dl.CopiedToClipboard = TryCopyToClipboard(content);
        dl.FilePath = filePath;
        dl.Success = true;
        return dl;
    }

    private void RunUpdateCheck(string lang, bool isManualCommand, string channelOverride)
    {
        UpdateCheckResult info = QueryUpdateInfo(channelOverride);
        if (!info.Success)
        {
            if (isManualCommand) SafeSendMessage(Msg("hrMsgUpdateCheckFailed", lang).Replace("%currentVersion%", ScriptVersion));
            return;
        }
        if (info.UpdateAvailable)
        {
            PluginSettings s = LoadSettings();
            if (isManualCommand || s.UpdateNotifyChat)
            {
                SafeSendMessage(Msg("hrMsgUpdateAvailable", lang)
                    .Replace("%currentVersion%", ScriptVersion)
                    .Replace("%latestVersion%", info.DisplayVersion)
                    .Replace("%url%", info.ReleaseUrl));
            }
        }
        else if (isManualCommand)
        {
            SafeSendMessage(Msg("hrMsgUpdateUpToDate", lang).Replace("%currentVersion%", ScriptVersion));
        }
    }

    // =========================================================================
    // 8. WPF DARK-MODE SETTINGS GUI (5 TABS + MULTI-SENSOR MANAGER)
    // =========================================================================
    public bool OpenSettingsGui()
    {
        try
        {
            EnsurePluginDirectoryAndReadmeLink();
            lock (GuiLock)
            {
                if (ActiveGuiWindow != null)
                {
                    try
                    {
                        ActiveGuiWindow.Dispatcher.Invoke(delegate
                        {
                            if (ActiveGuiWindow.WindowState == WindowState.Minimized)
                                ActiveGuiWindow.WindowState = WindowState.Normal;
                            ActiveGuiWindow.Activate();
                        });
                    }
                    catch { }
                    return true;
                }
            }

            var t = new Thread(new ThreadStart(delegate
            {
                try
                {
                    ShowSettingsWindowOnStaThread();
                }
                catch (Exception ex)
                {
                    CPH.LogError(LogTag + " GUI Fehler: " + SanitizeLogText(ex.Message));
                }
            }));
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            return true;
        }
        catch (Exception ex)
        {
            CPH.LogError(LogTag + " OpenSettingsGui: " + SanitizeLogText(ex.Message));
            return false;
        }
    }

    private void ShowSettingsWindowOnStaThread()
    {
        PluginSettings working = LoadSettings(true).Clone();
        DateTime lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
        bool isWindowClosed = false;
        string currentUiLang = ResolveGuiLanguage(working.Language);
        Action<string> applyGuiLanguage = null;
        int checkSeq = 0;
        bool isBindingLang = false;
        string activeChangelogMode = string.Equals(working.UpdateChannel, "stable", StringComparison.OrdinalIgnoreCase) ? "stable" : "dev";

        Window win = (Window)XamlReader.Parse(BuildSettingsXaml());
        string chanLabel = string.Equals(working.UpdateChannel, "dev", StringComparison.OrdinalIgnoreCase) ? "DEV" : "STABLE";
        win.Title = "Heart Rate Settings — v" + ScriptVersion + " (" + chanLabel + ")";
        win.Icon = CreatePluginWindowIcon();

        win.SourceInitialized += delegate
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                int dark = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
            }
            catch { }
        };

        lock (GuiLock) { ActiveGuiWindow = win; }

        Func<byte, byte, byte, SolidColorBrush> brush = delegate (byte r, byte g, byte b)
        {
            return new SolidColorBrush(Color.FromRgb(r, g, b));
        };

        // Header & Footer
        var txtVerBadge = (TextBlock)win.FindName("TxtVerBadge");
        var bdChanBadge = (Border)win.FindName("BdChanBadge");
        var txtChanBadge = (TextBlock)win.FindName("TxtChanBadge");
        var dotFooterStatus = (System.Windows.Shapes.Ellipse)win.FindName("DotFooterStatus");
        var txtFooterStatus = (TextBlock)win.FindName("TxtFooterStatus");
        var btnDefaults = (Button)win.FindName("BtnDefaults");
        var btnCancel = (Button)win.FindName("BtnCancel");
        var btnSave = (Button)win.FindName("BtnSave");

        // Top Nav & Tab Panels
        var navBtns = new Button[]
        {
            (Button)win.FindName("NavBtn0"),
            (Button)win.FindName("NavBtn1"),
            (Button)win.FindName("NavBtn2"),
            (Button)win.FindName("NavBtn3"),
            (Button)win.FindName("NavBtn4")
        };
        var tabPanels = new UIElement[]
        {
            (UIElement)win.FindName("TabPanel0"),
            (UIElement)win.FindName("TabPanel1"),
            (UIElement)win.FindName("TabPanel2"),
            (UIElement)win.FindName("TabPanel3"),
            (UIElement)win.FindName("TabPanel4")
        };

        // Tab 1 Sub-Navigation
        var tab1SubBtns = new Button[]
        {
            (Button)win.FindName("Tab1SubBtn0"),
            (Button)win.FindName("Tab1SubBtn1"),
            (Button)win.FindName("Tab1SubBtn2"),
            (Button)win.FindName("Tab1SubBtn3")
        };
        var tab1SubPanels = new UIElement[]
        {
            (UIElement)win.FindName("Tab1SubPanel0"),
            (UIElement)win.FindName("Tab1SubPanel1"),
            (UIElement)win.FindName("Tab1SubPanel2"),
            (UIElement)win.FindName("Tab1SubPanel3")
        };
        ConvertContainerToMasonry(tab1SubPanels[0] as FrameworkElement, 340.0, 3, 14.0);
        ConvertContainerToMasonry(tab1SubPanels[1] as FrameworkElement, 340.0, 3, 14.0);

        // Tab 1.0: Sensors & ANT+
        var listSensors = (ListBox)win.FindName("ListSensors");
        var txtNewSensorName = (TextBox)win.FindName("TxtNewSensorName");
        var txtNewSensorId = (TextBox)win.FindName("TxtNewSensorId");
        var btnAddSensor = (Button)win.FindName("BtnAddSensor");
        var btnScanSensor = (Button)win.FindName("BtnScanSensor");
        var btnConnSensor = (Button)win.FindName("BtnConnSensor");
        var btnDiscSensor = (Button)win.FindName("BtnDiscSensor");
        var btnPrimarySensor = (Button)win.FindName("BtnPrimarySensor");
        var btnEditSensor = (Button)win.FindName("BtnEditSensor");
        var btnDelSensor = (Button)win.FindName("BtnDelSensor");
        var txtUsbIndex = (TextBox)win.FindName("TxtUsbIndex");
        var txtMinInterval = (TextBox)win.FindName("TxtMinInterval");
        var txtWsEvent = (TextBox)win.FindName("TxtWsEvent");
        var chkAutoStartOnLaunch = (CheckBox)win.FindName("ChkAutoStartOnLaunch");
        var chkAutoReconnect = (CheckBox)win.FindName("ChkAutoReconnect");
        var chkWsBroadcast = (CheckBox)win.FindName("ChkWsBroadcast");
        var pwdAntKey = (PasswordBox)win.FindName("PwdAntKey");
        var txtAntKeyPlain = (TextBox)win.FindName("TxtAntKeyPlain");
        var btnToggleAntKey = (Button)win.FindName("BtnToggleAntKey");
        var btnSaveAntKey = (Button)win.FindName("BtnSaveAntKey");
        bool isAntKeyVisible = false;
        var cmbConnectionMode = (ComboBox)win.FindName("CmbConnectionMode");
        var txtDllStatus = (TextBlock)win.FindName("TxtDllStatus");
        if (cmbConnectionMode != null)
        {
            cmbConnectionMode.Items.Clear();
            cmbConnectionMode.Items.Add("ANT+ (USB-Stick)");
            cmbConnectionMode.Items.Add("Bluetooth LE (Windows)");
        }

        // Tab 1.1: Zones & Alerts
        var txtZoneNormal = (TextBox)win.FindName("TxtZoneNormal");
        var txtZoneElevated = (TextBox)win.FindName("TxtZoneElevated");
        var txtZoneHigh = (TextBox)win.FindName("TxtZoneHigh");
        var txtAlertThreshold = (TextBox)win.FindName("TxtAlertThreshold");
        var txtZoneCooldown = (TextBox)win.FindName("TxtZoneCooldown");
        var txtThresholdCooldown = (TextBox)win.FindName("TxtThresholdCooldown");
        var txtActionUpdated = (TextBox)win.FindName("TxtActionUpdated");
        var txtActionZone = (TextBox)win.FindName("TxtActionZone");
        var txtActionThreshold = (TextBox)win.FindName("TxtActionThreshold");
        var txtVarBpm = (TextBox)win.FindName("TxtVarBpm");
        var txtVarConnected = (TextBox)win.FindName("TxtVarConnected");
        var txtVarZone = (TextBox)win.FindName("TxtVarZone");
        var txtVarLastUpdate = (TextBox)win.FindName("TxtVarLastUpdate");

        // Tab 1.2: Live-Simulator
        var sldSimBpm = (Slider)win.FindName("SldSimBpm");
        var txtSimBpmVal = (TextBlock)win.FindName("TxtSimBpmVal");
        var btnSimSend = (Button)win.FindName("BtnSimSend");
        var btnStartMonitor = (Button)win.FindName("BtnStartMonitor");
        var btnStopMonitor = (Button)win.FindName("BtnStopMonitor");

        // Tab 1.3: Erweitert (Variablen)
        var listPluginVars = (ListBox)win.FindName("ListPluginVars");
        var txtVarValue = (TextBox)win.FindName("TxtVarValue");
        var btnVarReload = (Button)win.FindName("BtnVarReload");
        var btnVarApply = (Button)win.FindName("BtnVarApply");

        // Tab 2: Sprache & Texte (exact Zelda layout)
        var cmbLang = (ComboBox)win.FindName("CmbLang");
        var btnLoadTemplate = (Button)win.FindName("BtnLoadTemplate");
        var btnResetTexts = (Button)win.FindName("BtnResetTexts");
        var listMsgs = (ListBox)win.FindName("ListMsgs");
        var lblEditKey = (TextBlock)win.FindName("LblEditKey");
        var txtMsgEditor = (TextBox)win.FindName("TxtMsgEditor");
        var pnlTokens = (WrapPanel)win.FindName("PnlTokens");
        var txtChatPreview = (TextBlock)win.FindName("TxtChatPreview");

        // Tab 3: Update & Kanal
        var bdChanStable = (Border)win.FindName("BdChanStable");
        var bdChanDev = (Border)win.FindName("BdChanDev");
        var rbChanStable = (RadioButton)win.FindName("RbChanStable");
        var rbChanDev = (RadioButton)win.FindName("RbChanDev");
        var chkAutoUpdate = (CheckBox)win.FindName("ChkAutoUpdate");
        var chkUpdateNotify = (CheckBox)win.FindName("ChkUpdateNotify");
        var txtTokenStatus = (TextBlock)win.FindName("TxtTokenStatus");
        var pwdGitHubToken = (PasswordBox)win.FindName("PwdGitHubToken");
        var btnSaveToken = (Button)win.FindName("BtnSaveToken");
        var btnClearToken = (Button)win.FindName("BtnClearToken");
        var bdUpdBanner = (Border)win.FindName("BdUpdBanner");
        var txtUpdBannerVer = (TextBlock)win.FindName("TxtUpdBannerVer");
        var txtUpdBannerRemote = (TextBlock)win.FindName("TxtUpdBannerRemote");
        var txtUpdBannerStatus = (TextBlock)win.FindName("TxtUpdBannerStatus");
        var btnCheckNow = (Button)win.FindName("BtnCheckNow");
        var btnDlUpdate = (Button)win.FindName("BtnDlUpdate");
        var btnRollback = (Button)win.FindName("BtnRollback");
        var btnOpenUpdDir = (Button)win.FindName("BtnOpenUpdDir");

        // Tab 4: System & Status
        var txtLiveStatus = (TextBlock)win.FindName("TxtLiveStatus");
        var btnReloadSettings = (Button)win.FindName("BtnReloadSettings");
        var btnOpenGitHub = (Button)win.FindName("BtnOpenGitHub");
        var chkDebug = (CheckBox)win.FindName("ChkDebug");
        var btnOpenPluginDir = (Button)win.FindName("BtnOpenPluginDir");
        var btnOpenDataDir = (Button)win.FindName("BtnOpenDataDir");
        var btnOpenBackupsDir = (Button)win.FindName("BtnOpenBackupsDir");
        var btnMigrate = (Button)win.FindName("BtnMigrate");

        // Tab 5: Changelog
        var btnLogDev = (Button)win.FindName("BtnLogDev");
        var btnLogStable = (Button)win.FindName("BtnLogStable");
        var btnReloadChangelog = (Button)win.FindName("BtnReloadChangelog");
        var btnLogOpenGitHub = (Button)win.FindName("BtnLogOpenGitHub");
        var txtChangelogMeta = (TextBlock)win.FindName("TxtChangelogMeta");
        var pnlChangelogList = (StackPanel)win.FindName("PnlChangelogList");

        // Populate Language ComboBox (exact sbot_overlay_zelda items)
        string[] supportedLangs = new string[] { "de", "en", "es", "fr", "pt-br", "tr", "nl", "pl", "custom" };
        if (cmbLang != null)
        {
            cmbLang.Items.Clear();
            for (int i = 0; i < supportedLangs.Length; i++)
                cmbLang.Items.Add(supportedLangs[i]);
        }

        // Populate Message Keys ListBox
        if (listMsgs != null)
        {
            listMsgs.Items.Clear();
            for (int i = 0; i < CustomMessageKeys.Length; i++)
                listMsgs.Items.Add(CustomMessageKeys[i]);
        }

        // Populate Clickable Placeholder Chips
        string[] placeholders = new string[] { "%user%", "%currentVersion%", "%latestVersion%", "%filePath%", "%url%" };
        if (pnlTokens != null)
        {
            pnlTokens.Children.Clear();
            for (int i = 0; i < placeholders.Length; i++)
            {
                string tok = placeholders[i];
                var chip = new Button
                {
                    Content = tok,
                    Background = brush(42, 31, 66),
                    Foreground = brush(215, 194, 255),
                    BorderBrush = brush(107, 63, 160),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 6, 6),
                    FontSize = 11.5,
                    Cursor = Cursors.Hand
                };
                chip.Click += delegate
                {
                    if (txtMsgEditor == null) return;
                    int pos = txtMsgEditor.CaretIndex;
                    string cur = txtMsgEditor.Text ?? "";
                    if (pos < 0 || pos > cur.Length) pos = cur.Length;
                    txtMsgEditor.Text = cur.Insert(pos, tok);
                    txtMsgEditor.CaretIndex = pos + tok.Length;
                    txtMsgEditor.Focus();
                };
                pnlTokens.Children.Add(chip);
            }
        }

        Action updateChatPreview = delegate
        {
            if (txtChatPreview == null || txtMsgEditor == null) return;
            string raw = txtMsgEditor.Text ?? "";
            string preview = raw
                .Replace("%user%", "Neo")
                .Replace("%currentVersion%", ScriptVersion)
                .Replace("%latestVersion%", "1.1.0")
                .Replace("%filePath%", @".\plugins\sbot_heartrate\updates\1.1.0\update.sb")
                .Replace("%url%", GitHubRepoUrl + "/releases/latest");
            txtChatPreview.Text = preview;
        };

        Action refreshSelectedMsgEditor = delegate
        {
            if (listMsgs == null || txtMsgEditor == null) return;
            string key = listMsgs.SelectedItem != null ? listMsgs.SelectedItem.ToString() : (CustomMessageKeys.Length > 0 ? CustomMessageKeys[0] : "");
            if (lblEditKey != null) lblEditKey.Text = UiText("lang_edit_prefix", currentUiLang) + key;
            isBindingLang = true;
            try
            {
                string lang = NormalizeLanguage(working.Language);
                string val = "";
                if (lang == "custom" && working.CustomMessages != null && working.CustomMessages.TryGetValue(key, out string cv) && !string.IsNullOrEmpty(cv))
                    val = cv;
                else
                    val = GetBuiltInMessage(key, lang == "custom" ? "en" : lang);
                txtMsgEditor.Text = val;
                updateChatPreview();
            }
            finally { isBindingLang = false; }
        };

        if (listMsgs != null) listMsgs.SelectionChanged += delegate { refreshSelectedMsgEditor(); };
        if (cmbLang != null) cmbLang.SelectionChanged += delegate
        {
            if (isBindingLang || cmbLang.SelectedItem == null) return;
            working.Language = NormalizeLanguage(cmbLang.SelectedItem.ToString());
            applyGuiLanguage?.Invoke(working.Language);
            refreshSelectedMsgEditor();
        };
        if (txtMsgEditor != null) txtMsgEditor.TextChanged += delegate
        {
            updateChatPreview();
            if (isBindingLang || listMsgs == null || listMsgs.SelectedItem == null) return;
            string key = listMsgs.SelectedItem.ToString();
            if (working.CustomMessages == null) working.CustomMessages = new Dictionary<string, string>(StringComparer.Ordinal);
            working.CustomMessages[key] = txtMsgEditor.Text ?? "";
            if (!string.Equals(working.Language, "custom", StringComparison.OrdinalIgnoreCase))
            {
                working.Language = "custom";
                isBindingLang = true;
                try { if (cmbLang != null) cmbLang.SelectedItem = "custom"; } finally { isBindingLang = false; }
                applyGuiLanguage?.Invoke("custom");
            }
        };
        if (btnLoadTemplate != null) btnLoadTemplate.Click += delegate
        {
            string baseLang = NormalizeLanguage(working.Language);
            if (baseLang == "custom") baseLang = "en";
            if (working.CustomMessages == null) working.CustomMessages = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < CustomMessageKeys.Length; i++)
                working.CustomMessages[CustomMessageKeys[i]] = GetBuiltInMessage(CustomMessageKeys[i], baseLang);
            working.Language = "custom";
            isBindingLang = true;
            try { if (cmbLang != null) cmbLang.SelectedItem = "custom"; } finally { isBindingLang = false; }
            applyGuiLanguage?.Invoke("custom");
            refreshSelectedMsgEditor();
        };
        if (btnResetTexts != null) btnResetTexts.Click += delegate
        {
            if (working.CustomMessages != null) working.CustomMessages.Clear();
            refreshSelectedMsgEditor();
        };

        Action<string> applyChanVisuals = delegate (string ch)
        {
            bool isDev = string.Equals(ch, "dev", StringComparison.OrdinalIgnoreCase);
            if (txtVerBadge != null) txtVerBadge.Text = "v" + ScriptVersion;
            if (txtChanBadge != null)
            {
                txtChanBadge.Text = UiText(isDev ? "hdr_chan_dev" : "hdr_chan_stable", currentUiLang);
                txtChanBadge.Foreground = isDev ? brush(251, 191, 36) : brush(74, 222, 128);
            }
            if (bdChanBadge != null)
            {
                bdChanBadge.Background = isDev ? brush(58, 43, 18) : brush(20, 50, 34);
                bdChanBadge.BorderBrush = isDev ? brush(180, 116, 9) : brush(34, 197, 94);
            }
            if (bdChanStable != null) bdChanStable.BorderBrush = !isDev ? brush(145, 70, 255) : brush(50, 50, 66);
            if (bdChanDev != null) bdChanDev.BorderBrush = isDev ? brush(145, 70, 255) : brush(50, 50, 66);
            win.Title = UiText("hdr_title", currentUiLang) + " — v" + ScriptVersion + " (" + (isDev ? "DEV" : "STABLE") + ")";
        };

        Action<string, string, string, string> styleUpdateBanner = delegate (string state, string verText, string remoteText, string statusText)
        {
            if (bdUpdBanner == null) return;
            Color bg, brd, fgVer, fgRem, fgSt;
            if (state == "ok")
            {
                bg = Color.FromRgb(20, 43, 32); brd = Color.FromRgb(34, 197, 94);
                fgVer = Color.FromRgb(74, 222, 128); fgRem = Color.FromRgb(134, 239, 172); fgSt = Color.FromRgb(208, 245, 224);
            }
            else if (state == "outdated")
            {
                bg = Color.FromRgb(46, 22, 27); brd = Color.FromRgb(239, 68, 68);
                fgVer = Color.FromRgb(248, 113, 113); fgRem = Color.FromRgb(252, 165, 165); fgSt = Color.FromRgb(254, 202, 202);
            }
            else
            {
                bg = Color.FromRgb(46, 36, 20); brd = Color.FromRgb(245, 158, 11);
                fgVer = Color.FromRgb(252, 211, 77); fgRem = Color.FromRgb(252, 211, 77); fgSt = Color.FromRgb(253, 230, 138);
            }
            bdUpdBanner.Background = new SolidColorBrush(bg);
            bdUpdBanner.BorderBrush = new SolidColorBrush(brd);
            if (txtUpdBannerVer != null) { txtUpdBannerVer.Text = verText; txtUpdBannerVer.Foreground = new SolidColorBrush(fgVer); }
            if (txtUpdBannerRemote != null) { txtUpdBannerRemote.Text = remoteText; txtUpdBannerRemote.Foreground = new SolidColorBrush(fgRem); }
            if (txtUpdBannerStatus != null) { txtUpdBannerStatus.Text = statusText; txtUpdBannerStatus.Foreground = new SolidColorBrush(fgSt); }
        };

        string lastSensorListSignature = null;
        Action refreshSensorList = delegate
        {
            if (listSensors == null) return;
            HeartRateBridgeService bridge;
            lock (StateLock) { bridge = SharedBridge; }

            var entries = new List<Tuple<string, bool>>();
            var sigBuilder = new StringBuilder();
            for (int i = 0; i < working.SavedSensors.Count; i++)
            {
                SensorProfile p = working.SavedSensors[i];
                string badge = p.IsPrimary ? " [PRIMARY]" : "";
                string idStr = p.DeviceNumber == 0 ? "Wildcard" : ("ID: " + p.DeviceNumber);
                SensorRuntimeState st = bridge != null ? bridge.GetSensorState(p.Slug) : null;
                bool isConn = st != null && st.Connected;
                string statusIcon = isConn ? "🟢 " : "⚪ ";
                string statusTag = isConn
                    ? (st.LastBpm > 0 ? (" [VERBUNDEN • " + st.LastBpm + " BPM]") : " [VERBUNDEN]")
                    : " [OFFLINE]";
                string line = statusIcon + (i + 1) + ". " + p.Name + " (" + idStr + ")" + badge + statusTag;
                entries.Add(Tuple.Create(line, isConn));
                sigBuilder.Append(line).Append('|');
            }

            string newSig = sigBuilder.ToString();
            if (string.Equals(newSig, lastSensorListSignature, StringComparison.Ordinal)) return;
            lastSensorListSignature = newSig;

            int prevSel = listSensors.SelectedIndex;
            listSensors.Items.Clear();
            var greenBrush = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            var mutedBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            for (int i = 0; i < entries.Count; i++)
            {
                listSensors.Items.Add(new ListBoxItem
                {
                    Content = entries[i].Item1,
                    Foreground = entries[i].Item2 ? greenBrush : mutedBrush
                });
            }
            if (prevSel >= 0 && prevSel < listSensors.Items.Count)
                listSensors.SelectedIndex = prevSel;
        };

        var cmbVarCat = win.FindName("CmbVarCat") as ComboBox;
        var txtVarSearch = win.FindName("TxtVarSearch") as TextBox;
        var txtVarSelKey = win.FindName("TxtVarSelKey") as TextBlock;
        var btnVarReset = win.FindName("BtnVarReset") as Button;
        var btnVarUnset = win.FindName("BtnVarUnset") as Button;
        var txtCustomVarKey = win.FindName("TxtCustomVarKey") as TextBox;
        var txtCustomVarVal = win.FindName("TxtCustomVarVal") as TextBox;
        var btnCustomVarApply = win.FindName("BtnCustomVarApply") as Button;
        if (cmbVarCat != null && cmbVarCat.Items.Count == 0)
        {
            cmbVarCat.Items.Add("Alle Kategorien");
            cmbVarCat.Items.Add("Sensor & Live");
            cmbVarCat.Items.Add("System & Update");
            cmbVarCat.SelectedIndex = 0;
        }
        var varMetaList = new Tuple<string, string, string>[]
        {
            Tuple.Create(working.VarBpmName, "Sensor & Live", "0"),
            Tuple.Create(working.VarConnectedName, "Sensor & Live", "False"),
            Tuple.Create(working.VarZoneName, "Sensor & Live", "normal"),
            Tuple.Create(working.VarLastUpdateName, "Sensor & Live", ""),
            Tuple.Create(VarScriptVersion, "System & Update", ScriptVersion),
            Tuple.Create(VarUpdateChannel, "System & Update", working.UpdateChannel ?? "stable")
        };
        var visibleVarKeys = new List<string>();

        Action refreshVarsList = delegate
        {
            if (listPluginVars == null) return;
            string cat = cmbVarCat != null && cmbVarCat.SelectedItem != null ? cmbVarCat.SelectedItem.ToString() : "Alle Kategorien";
            string q = txtVarSearch != null ? (txtVarSearch.Text ?? "").Trim() : "";
            listPluginVars.Items.Clear();
            visibleVarKeys.Clear();
            for (int i = 0; i < varMetaList.Length; i++)
            {
                string k = varMetaList[i].Item1;
                string c = varMetaList[i].Item2;
                if (cat != "Alle Kategorien" && !string.Equals(c, cat, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrEmpty(q) && k.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string val = GetGlobalStringRaw(k);
                visibleVarKeys.Add(k);
                listPluginVars.Items.Add("[STR]  " + k + "  =  " + (string.IsNullOrEmpty(val) ? "\"\"" : val));
            }
            if (listPluginVars.Items.Count > 0 && listPluginVars.SelectedIndex < 0)
                listPluginVars.SelectedIndex = 0;
        };

        Action refreshTokenStatus = delegate
        {
            if (txtTokenStatus == null) return;
            bool hasTok = !string.IsNullOrEmpty(GetOptionalGitHubToken());
            txtTokenStatus.Text = hasTok
                ? "🔒 Gespeichert in data\\github_token.txt (Windows DPAPI verschlüsselt)"
                : UiText("upd_tok_none", currentUiLang);
            txtTokenStatus.Foreground = hasTok
                ? new SolidColorBrush(Color.FromRgb(74, 222, 128))
                : new SolidColorBrush(Color.FromRgb(154, 154, 176));
        };

        Action<string> loadChangelogAsync = delegate (string mode)
        {
            activeChangelogMode = mode;
            if (txtChangelogMeta != null) txtChangelogMeta.Text = UiTextFmt("chg_loading", currentUiLang, mode == "stable" ? "Releases" : "Dev Commits");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string url = mode == "stable" ? GitHubReleasesListUrl : GitHubDevCommitsListUrl;
                string json = HttpGetBounded(url, "api.github.com", "application/vnd.github+json", UpdateCheckTimeoutMs, MaxReleaseJsonBytes);
                if (isWindowClosed) return;
                try
                {
                    win.Dispatcher.Invoke(delegate
                    {
                        if (isWindowClosed) return;
                        if (pnlChangelogList == null) return;
                        pnlChangelogList.Children.Clear();
                        if (string.IsNullOrEmpty(json))
                        {
                            if (txtChangelogMeta != null) txtChangelogMeta.Text = UiText("chg_empty", currentUiLang);
                            return;
                        }
                        try
                        {
                            JArray arr = JArray.Parse(json);
                            bool isDev = mode != "stable";
                            for (int i = 0; i < arr.Count; i++)
                            {
                                JObject item = arr[i] as JObject;
                                if (item == null) continue;
                                string title = isDev
                                    ? (item.SelectToken("commit.message")?.ToString() ?? "").Split('\n')[0].Trim()
                                    : (item["name"]?.ToString() ?? item["tag_name"]?.ToString() ?? "").Trim();
                                string shaOrTag = isDev
                                    ? ((item["sha"]?.ToString() ?? "").Length >= 7 ? item["sha"].ToString().Substring(0, 7) : "")
                                    : (item["tag_name"]?.ToString() ?? "");
                                string rawDate = isDev
                                    ? (item.SelectToken("commit.author.date")?.ToString() ?? item.SelectToken("commit.committer.date")?.ToString() ?? "")
                                    : (item["published_at"]?.ToString() ?? item["created_at"]?.ToString() ?? "");
                                string dateStr = "";
                                DateTime dtParsed;
                                if (!string.IsNullOrEmpty(rawDate) && DateTime.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out dtParsed))
                                    dateStr = dtParsed.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
                                string htmlUrl = item["html_url"]?.ToString() ?? GitHubRepoUrl;

                                string badgeText = isDev ? "COMMIT" : "RELEASE";
                                string lowerT = title.ToLowerInvariant();
                                if (isDev)
                                {
                                    if (lowerT.StartsWith("fix") || lowerT.Contains("bugfix") || lowerT.Contains("hotfix")) badgeText = "FIX";
                                    else if (lowerT.StartsWith("feat") || lowerT.StartsWith("add ")) badgeText = "FEAT";
                                    else if (lowerT.StartsWith("chore") || lowerT.StartsWith("refactor") || lowerT.StartsWith("docs")) badgeText = "CHORE";
                                }

                                SolidColorBrush bBg = new SolidColorBrush(Color.FromRgb(34, 34, 46));
                                SolidColorBrush bBd = new SolidColorBrush(Color.FromRgb(78, 78, 102));
                                SolidColorBrush bFg = new SolidColorBrush(Color.FromRgb(210, 210, 228));
                                if (badgeText == "FIX") { bBg = new SolidColorBrush(Color.FromRgb(20, 50, 34)); bBd = new SolidColorBrush(Color.FromRgb(34, 197, 94)); bFg = new SolidColorBrush(Color.FromRgb(74, 222, 128)); }
                                else if (badgeText == "FEAT" || badgeText == "RELEASE") { bBg = new SolidColorBrush(Color.FromRgb(46, 34, 72)); bBd = new SolidColorBrush(Color.FromRgb(145, 70, 255)); bFg = new SolidColorBrush(Color.FromRgb(196, 155, 255)); }

                                var card = new Border { Background = new SolidColorBrush(Color.FromRgb(23, 23, 30)), BorderBrush = new SolidColorBrush(Color.FromRgb(50, 50, 66)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 6) };
                                var stack = new StackPanel();
                                var topDock = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };

                                string openUrl = htmlUrl;
                                var btnOpen = new Button { Content = "↗ GitHub", Style = (Style)win.FindResource("DarkButton"), Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5 };
                                btnOpen.Click += delegate { try { Process.Start(new ProcessStartInfo(openUrl) { UseShellExecute = true }); } catch { } };
                                DockPanel.SetDock(btnOpen, Dock.Right);
                                topDock.Children.Add(btnOpen);

                                var leftMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                                var badge = new Border { Background = bBg, BorderBrush = bBd, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 8, 0) };
                                badge.Child = new TextBlock { Text = badgeText, Foreground = bFg, FontSize = 10.5, FontWeight = FontWeights.Bold };
                                leftMeta.Children.Add(badge);
                                if (!string.IsNullOrEmpty(shaOrTag))
                                    leftMeta.Children.Add(new TextBlock { Text = shaOrTag, Foreground = new SolidColorBrush(Color.FromRgb(167, 139, 250)), FontFamily = new FontFamily("Consolas"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                                if (!string.IsNullOrEmpty(dateStr))
                                    leftMeta.Children.Add(new TextBlock { Text = dateStr, Foreground = new SolidColorBrush(Color.FromRgb(140, 140, 165)), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
                                DockPanel.SetDock(leftMeta, Dock.Left);
                                topDock.Children.Add(leftMeta);

                                stack.Children.Add(topDock);
                                stack.Children.Add(new TextBlock { Text = title, Foreground = new SolidColorBrush(Color.FromRgb(240, 240, 248)), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                                card.Child = stack;
                                pnlChangelogList.Children.Add(card);
                            }
                            if (txtChangelogMeta != null)
                                txtChangelogMeta.Text = "Quelle: " + GitHubRepoOwner + "/" + GitHubRepoName + " (Branch: " + (isDev ? "dev" : "main") + ")  •  " + arr.Count + " Einträge  •  Stand: " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                        }
                        catch
                        {
                            if (txtChangelogMeta != null) txtChangelogMeta.Text = UiText("chg_empty", currentUiLang);
                        }
                    });
                }
                catch { }
            });
        };

        Action bindToUi = delegate
        {
            applyChanVisuals(working.UpdateChannel);
            if (txtFooterStatus != null) txtFooterStatus.Text = "Bereit  •  " + FormatChatSafePath(GetSettingsFilePath(), false);
            if (txtUsbIndex != null) txtUsbIndex.Text = working.UsbDeviceNumber.ToString(CultureInfo.InvariantCulture);
            if (txtMinInterval != null) txtMinInterval.Text = working.MinUpdateIntervalMs.ToString(CultureInfo.InvariantCulture);
            if (txtWsEvent != null) txtWsEvent.Text = working.WebSocketEventName;
            if (chkAutoStartOnLaunch != null) chkAutoStartOnLaunch.IsChecked = working.AutoStartOnLaunch;
            if (chkAutoReconnect != null) chkAutoReconnect.IsChecked = working.AutoReconnect;
            if (chkWsBroadcast != null) chkWsBroadcast.IsChecked = working.EnableWebSocketBroadcast;
            if (txtZoneNormal != null) txtZoneNormal.Text = working.ZoneNormalMin.ToString(CultureInfo.InvariantCulture);
            if (txtZoneElevated != null) txtZoneElevated.Text = working.ZoneElevatedMin.ToString(CultureInfo.InvariantCulture);
            if (txtZoneHigh != null) txtZoneHigh.Text = working.ZoneHighMin.ToString(CultureInfo.InvariantCulture);
            if (txtAlertThreshold != null) txtAlertThreshold.Text = working.AlertThresholdBpm.ToString(CultureInfo.InvariantCulture);
            if (txtZoneCooldown != null) txtZoneCooldown.Text = working.ZoneChangeCooldownSec.ToString(CultureInfo.InvariantCulture);
            if (txtThresholdCooldown != null) txtThresholdCooldown.Text = working.ThresholdCooldownSec.ToString(CultureInfo.InvariantCulture);
            if (txtActionUpdated != null) txtActionUpdated.Text = working.ActionOnUpdated;
            if (txtActionZone != null) txtActionZone.Text = working.ActionOnZoneChanged;
            if (txtActionThreshold != null) txtActionThreshold.Text = working.ActionOnThresholdReached;
            if (txtVarBpm != null) txtVarBpm.Text = working.VarBpmName;
            if (txtVarConnected != null) txtVarConnected.Text = working.VarConnectedName;
            if (txtVarZone != null) txtVarZone.Text = working.VarZoneName;
            if (txtVarLastUpdate != null) txtVarLastUpdate.Text = working.VarLastUpdateName;
            bool isDev = string.Equals(working.UpdateChannel, "dev", StringComparison.OrdinalIgnoreCase);
            if (rbChanDev != null) rbChanDev.IsChecked = isDev;
            if (rbChanStable != null) rbChanStable.IsChecked = !isDev;
            if (chkAutoUpdate != null) chkAutoUpdate.IsChecked = working.CheckForUpdates;
            if (chkUpdateNotify != null) chkUpdateNotify.IsChecked = working.UpdateNotifyChat;
            if (chkDebug != null) chkDebug.IsChecked = working.DebugMode;

            isBindingLang = true;
            try
            {
                if (cmbLang != null) cmbLang.SelectedItem = NormalizeLanguage(working.Language);
                if (listMsgs != null && listMsgs.SelectedIndex < 0 && listMsgs.Items.Count > 0) listMsgs.SelectedIndex = 0;
            }
            finally { isBindingLang = false; }
            refreshSelectedMsgEditor();

            if (cmbConnectionMode != null)
                cmbConnectionMode.SelectedIndex = string.Equals(working.ConnectionMode, "ble", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            bool isBleMode = string.Equals(working.ConnectionMode, "ble", StringComparison.OrdinalIgnoreCase);
            bool dllsOk = isBleMode || AntManagedReflectionTransport.CheckSdkDllsPresent(ResolveLibDirectory(working.LibDirectory), out string dllInfo);
            string dllInfoText = isBleMode ? "Bluetooth LE (Windows) — keine externen DLLs nötig" : "";
            if (!isBleMode) AntManagedReflectionTransport.CheckSdkDllsPresent(ResolveLibDirectory(working.LibDirectory), out dllInfoText);
            if (txtDllStatus != null)
            {
                txtDllStatus.Text = isBleMode ? dllInfoText : ("SDK-DLLs: " + dllInfoText);
                txtDllStatus.Foreground = dllsOk ? brush(74, 222, 128) : brush(248, 113, 113);
            }
            if (txtFooterStatus != null)
            {
                if (!dllsOk)
                {
                    txtFooterStatus.Text = "⚠ ANT+ SDK-DLLs fehlen (" + dllInfoText + ")  •  Bitte in " + FormatChatSafePath(ResolveLibDirectory(working.LibDirectory), false) + " ablegen";
                    txtFooterStatus.Foreground = brush(248, 113, 113);
                    if (dotFooterStatus != null) dotFooterStatus.Fill = brush(239, 68, 68);
                }
                else
                {
                    txtFooterStatus.Text = (isBleMode ? "Bereit (Bluetooth LE)  •  " : "Bereit  •  ") + FormatChatSafePath(GetSettingsFilePath(), false);
                    txtFooterStatus.Foreground = brush(154, 154, 176);
                    if (dotFooterStatus != null) dotFooterStatus.Fill = brush(34, 197, 94);
                }
            }
            refreshSensorList();
            refreshVarsList();
            refreshTokenStatus();
            string savedAntKey = ReadSecretFile(AntNetworkKeyFileName);
            if (!string.IsNullOrEmpty(savedAntKey))
            {
                if (pwdAntKey != null && string.IsNullOrEmpty(pwdAntKey.Password)) pwdAntKey.Password = savedAntKey;
                if (txtAntKeyPlain != null && string.IsNullOrEmpty(txtAntKeyPlain.Text)) txtAntKeyPlain.Text = savedAntKey;
            }
        };

        Action readFromUi = delegate
        {
            if (cmbConnectionMode != null) working.ConnectionMode = cmbConnectionMode.SelectedIndex == 1 ? "ble" : "ant";
            if (txtUsbIndex != null && byte.TryParse(txtUsbIndex.Text, out byte usbIdx)) working.UsbDeviceNumber = usbIdx;
            if (txtMinInterval != null && int.TryParse(txtMinInterval.Text, out int minMs)) working.MinUpdateIntervalMs = minMs;
            if (txtWsEvent != null) working.WebSocketEventName = txtWsEvent.Text.Trim();
            if (chkAutoStartOnLaunch != null) working.AutoStartOnLaunch = chkAutoStartOnLaunch.IsChecked == true;
            if (chkAutoReconnect != null) working.AutoReconnect = chkAutoReconnect.IsChecked == true;
            if (chkWsBroadcast != null) working.EnableWebSocketBroadcast = chkWsBroadcast.IsChecked == true;
            if (txtZoneNormal != null && int.TryParse(txtZoneNormal.Text, out int zn)) working.ZoneNormalMin = zn;
            if (txtZoneElevated != null && int.TryParse(txtZoneElevated.Text, out int ze)) working.ZoneElevatedMin = ze;
            if (txtZoneHigh != null && int.TryParse(txtZoneHigh.Text, out int zh)) working.ZoneHighMin = zh;
            if (txtAlertThreshold != null && int.TryParse(txtAlertThreshold.Text, out int at)) working.AlertThresholdBpm = at;
            if (txtZoneCooldown != null && int.TryParse(txtZoneCooldown.Text, out int zc)) working.ZoneChangeCooldownSec = zc;
            if (txtThresholdCooldown != null && int.TryParse(txtThresholdCooldown.Text, out int tc)) working.ThresholdCooldownSec = tc;
            if (txtActionUpdated != null) working.ActionOnUpdated = txtActionUpdated.Text.Trim();
            if (txtActionZone != null) working.ActionOnZoneChanged = txtActionZone.Text.Trim();
            if (txtActionThreshold != null) working.ActionOnThresholdReached = txtActionThreshold.Text.Trim();
            if (txtVarBpm != null) working.VarBpmName = txtVarBpm.Text.Trim();
            if (txtVarConnected != null) working.VarConnectedName = txtVarConnected.Text.Trim();
            if (txtVarZone != null) working.VarZoneName = txtVarZone.Text.Trim();
            if (txtVarLastUpdate != null) working.VarLastUpdateName = txtVarLastUpdate.Text.Trim();
            if (rbChanDev != null) working.UpdateChannel = rbChanDev.IsChecked == true ? "dev" : "stable";
            if (chkAutoUpdate != null) working.CheckForUpdates = chkAutoUpdate.IsChecked == true;
            if (chkUpdateNotify != null) working.UpdateNotifyChat = chkUpdateNotify.IsChecked == true;
            if (chkDebug != null) working.DebugMode = chkDebug.IsChecked == true;
            if (cmbLang != null && cmbLang.SelectedItem != null)
                working.Language = NormalizeLanguage(cmbLang.SelectedItem.ToString());
        };

        // Exact Zelda Top-Nav & Sub-Nav Active Highlighting
        Action<int> selectMainTab = delegate (int idx)
        {
            for (int i = 0; i < tabPanels.Length; i++)
            {
                bool active = (i == idx);
                if (tabPanels[i] != null) tabPanels[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                if (navBtns[i] != null)
                {
                    navBtns[i].Foreground = active ? brush(255, 255, 255) : brush(154, 154, 176);
                    navBtns[i].Background = active ? brush(34, 29, 49) : Brushes.Transparent;
                    navBtns[i].BorderBrush = active ? brush(145, 70, 255) : Brushes.Transparent;
                    navBtns[i].FontWeight = active ? FontWeights.Bold : FontWeights.Medium;
                }
            }
            if (idx == 4) loadChangelogAsync(activeChangelogMode);
        };

        Action<int> selectSubTab = delegate (int idx)
        {
            for (int i = 0; i < tab1SubPanels.Length; i++)
            {
                bool active = (i == idx);
                if (tab1SubPanels[i] != null) tab1SubPanels[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                if (tab1SubBtns[i] != null)
                {
                    tab1SubBtns[i].Background = active ? brush(46, 34, 72) : brush(42, 42, 56);
                    tab1SubBtns[i].BorderBrush = active ? brush(145, 70, 255) : brush(66, 66, 86);
                    tab1SubBtns[i].Foreground = active ? brush(215, 194, 255) : brush(220, 220, 235);
                }
            }
        };

        for (int i = 0; i < navBtns.Length; i++)
        {
            int capture = i;
            if (navBtns[i] != null) navBtns[i].Click += delegate { selectMainTab(capture); };
        }
        for (int i = 0; i < tab1SubBtns.Length; i++)
        {
            int capture = i;
            if (tab1SubBtns[i] != null) tab1SubBtns[i].Click += delegate { selectSubTab(capture); };
        }

        // Sensor Management Buttons
        Action<int> openEditSensorDialog = delegate (int idx)
        {
            if (idx < 0 || idx >= working.SavedSensors.Count) return;
            SensorProfile profile = working.SavedSensors[idx];
            ushort oldId = profile.DeviceNumber;
            if (!ShowEditSensorDialog(win, profile, working.SavedSensors)) return;

            profile.Slug = MakeUniqueSlug(profile.Name, working.SavedSensors, profile);
            SaveSettings(working);
            lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
            if (SharedManager != null) SharedManager.UpsertSensor(oldId, profile, true);
            if (SharedBleMonitor != null) SharedBleMonitor.UpdateSensor(oldId, profile);
            refreshSensorList();
            if (listSensors != null && idx < listSensors.Items.Count) listSensors.SelectedIndex = idx;
            if (txtFooterStatus != null)
            {
                txtFooterStatus.Text = "✅ Sensor aktualisiert: " + profile.Name + " (ID " + profile.DeviceNumber + ")";
                txtFooterStatus.Foreground = brush(74, 222, 128);
                if (dotFooterStatus != null) dotFooterStatus.Fill = brush(34, 197, 94);
            }
        };

        if (btnAddSensor != null) btnAddSensor.Click += delegate
        {
            string sName = txtNewSensorName != null ? txtNewSensorName.Text.Trim() : "";
            if (string.IsNullOrEmpty(sName)) sName = "Sensor " + (working.SavedSensors.Count + 1);
            ushort sId = 0;
            if (txtNewSensorId != null) ushort.TryParse(txtNewSensorId.Text.Trim(), out sId);
            var added = new SensorProfile
            {
                Name = sName,
                Slug = MakeUniqueSlug(sName, working.SavedSensors, null),
                DeviceNumber = sId,
                TransmissionType = 0,
                AutoConnect = true,
                IsPrimary = working.SavedSensors.Count == 0
            };
            working.SavedSensors.Add(added);
            SaveSettings(working);
            lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
            if (SharedManager != null) SharedManager.UpsertSensor(added.DeviceNumber, added, true);
            if (SharedBleMonitor != null && added.AutoConnect) SharedBleMonitor.ConnectSensor(added);
            refreshSensorList();
        };
        if (btnEditSensor != null) btnEditSensor.Click += delegate
        {
            int idx = listSensors != null ? listSensors.SelectedIndex : -1;
            openEditSensorDialog(idx);
        };
        if (listSensors != null) listSensors.MouseDoubleClick += delegate
        {
            int idx = listSensors.SelectedIndex;
            if (idx >= 0) openEditSensorDialog(idx);
        };
        if (btnPrimarySensor != null) btnPrimarySensor.Click += delegate
        {
            int idx = listSensors != null ? listSensors.SelectedIndex : -1;
            if (idx < 0 || idx >= working.SavedSensors.Count) return;
            for (int i = 0; i < working.SavedSensors.Count; i++) working.SavedSensors[i].IsPrimary = (i == idx);
            SaveSettings(working);
            lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
            refreshSensorList();
        };
        if (btnDelSensor != null) btnDelSensor.Click += delegate
        {
            int idx = listSensors != null ? listSensors.SelectedIndex : -1;
            if (idx < 0 || idx >= working.SavedSensors.Count) return;
            ushort delId = working.SavedSensors[idx].DeviceNumber;
            working.SavedSensors.RemoveAt(idx);
            if (working.SavedSensors.Count > 0) working.SavedSensors[0].IsPrimary = true;
            SaveSettings(working);
            lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
            if (SharedManager != null) SharedManager.RemoveSensor(delId);
            if (SharedBleMonitor != null) SharedBleMonitor.DisconnectSensor(delId);
            refreshSensorList();
        };
        if (btnConnSensor != null) btnConnSensor.Click += delegate
        {
            int idx = listSensors != null ? listSensors.SelectedIndex : -1;
            if (idx < 0 || idx >= working.SavedSensors.Count) return;
            SensorProfile prof = working.SavedSensors[idx];
            bool isBle = string.Equals(working.ConnectionMode, "ble", StringComparison.OrdinalIgnoreCase);
            if (isBle)
            {
                if (SharedBleMonitor == null) StartMonitor();
                bool ok = SharedBleMonitor != null && SharedBleMonitor.ConnectSensor(prof);
                if (txtFooterStatus != null)
                {
                    txtFooterStatus.Text = ok ? ("✅ Verbunden (BLE): " + prof.Name) : ("⚠ " + (SharedBleMonitor != null ? SharedBleMonitor.StatusText : "BLE-Verbindung fehlgeschlagen"));
                    txtFooterStatus.Foreground = ok ? brush(74, 222, 128) : brush(248, 113, 113);
                    if (dotFooterStatus != null) dotFooterStatus.Fill = ok ? brush(34, 197, 94) : brush(239, 68, 68);
                }
            }
            else
            {
                if (SharedManager == null || !SharedManager.IsRunning) StartMonitor();
                bool ok = SharedManager != null && SharedManager.ConnectSensor(prof.DeviceNumber);
                if (txtFooterStatus != null)
                {
                    txtFooterStatus.Text = ok ? ("✅ Verbunden (ANT+): " + prof.Name) : "⚠ ANT+ Verbindung fehlgeschlagen (USB-Stick/Kanal prüfen)";
                    txtFooterStatus.Foreground = ok ? brush(74, 222, 128) : brush(248, 113, 113);
                    if (dotFooterStatus != null) dotFooterStatus.Fill = ok ? brush(34, 197, 94) : brush(239, 68, 68);
                }
            }
        };
        if (btnDiscSensor != null) btnDiscSensor.Click += delegate
        {
            int idx = listSensors != null ? listSensors.SelectedIndex : -1;
            if (idx < 0 || idx >= working.SavedSensors.Count) return;
            SensorProfile prof = working.SavedSensors[idx];
            if (SharedManager != null) SharedManager.DisconnectSensor(prof.DeviceNumber);
            if (SharedBleMonitor != null) SharedBleMonitor.DisconnectSensor(prof.DeviceNumber);
            if (txtFooterStatus != null)
            {
                txtFooterStatus.Text = "⏹ Manuell getrennt: " + prof.Name + " (bleibt in dieser Sitzung getrennt)";
                txtFooterStatus.Foreground = brush(251, 191, 36);
                if (dotFooterStatus != null) dotFooterStatus.Fill = brush(245, 158, 11);
            }
        };
        if (cmbConnectionMode != null) cmbConnectionMode.SelectionChanged += delegate
        {
            bool bleSelected = cmbConnectionMode.SelectedIndex == 1;
            working.ConnectionMode = bleSelected ? "ble" : "ant";
            if (bleSelected)
            {
                if (txtDllStatus != null) { txtDllStatus.Text = "Bluetooth LE (Windows) — keine externen DLLs nötig"; txtDllStatus.Foreground = brush(74, 222, 128); }
                if (txtFooterStatus != null) { txtFooterStatus.Text = "Bereit (Bluetooth LE)  •  " + FormatChatSafePath(GetSettingsFilePath(), false); txtFooterStatus.Foreground = brush(154, 154, 176); }
                if (dotFooterStatus != null) dotFooterStatus.Fill = brush(34, 197, 94);
            }
            else
            {
                bool ok = AntManagedReflectionTransport.CheckSdkDllsPresent(ResolveLibDirectory(working.LibDirectory), out string info);
                if (txtDllStatus != null) { txtDllStatus.Text = "SDK-DLLs: " + info; txtDllStatus.Foreground = ok ? brush(74, 222, 128) : brush(248, 113, 113); }
                if (txtFooterStatus != null)
                {
                    txtFooterStatus.Text = ok ? ("Bereit  •  " + FormatChatSafePath(GetSettingsFilePath(), false)) : ("⚠ ANT+ SDK-DLLs fehlen (" + info + ")");
                    txtFooterStatus.Foreground = ok ? brush(154, 154, 176) : brush(248, 113, 113);
                }
                if (dotFooterStatus != null) dotFooterStatus.Fill = ok ? brush(34, 197, 94) : brush(239, 68, 68);
            }
        };
        if (btnScanSensor != null) btnScanSensor.Click += delegate
        {
            readFromUi();
            SaveSettings(working);
            lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
            bool isBleMode = string.Equals(working.ConnectionMode, "ble", StringComparison.OrdinalIgnoreCase);
            if (!isBleMode)
            {
                if (SharedManager == null || !SharedManager.IsRunning)
                {
                    bool started = StartMonitor();
                    if (!started || SharedManager == null || !SharedManager.IsRunning)
                    {
                        string reason = SharedManager != null && !string.IsNullOrEmpty(SharedManager.TransportStatus)
                            ? SharedManager.TransportStatus
                            : "ANT+ Monitor konnte nicht gestartet werden (USB-Stick, SDK-DLLs oder Network Key prüfen — siehe Streamer.bot Log).";
                        if (txtFooterStatus != null)
                        {
                            txtFooterStatus.Text = "⚠ " + reason;
                            txtFooterStatus.Foreground = brush(248, 113, 113);
                            if (dotFooterStatus != null) dotFooterStatus.Fill = brush(239, 68, 68);
                        }
                        MessageBox.Show(win, reason, "ANT+ Scan", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
            }
            ShowScanSensorsDialog(win, working, isBleMode, delegate (SensorProfile imported)
            {
                working.SavedSensors.Add(imported);
                SaveSettings(working);
                lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
                if (isBleMode)
                {
                    if (SharedBleMonitor == null) StartMonitor();
                    if (SharedBleMonitor != null && imported.AutoConnect) SharedBleMonitor.ConnectSensor(imported);
                }
                else
                {
                    if (SharedManager != null) SharedManager.UpsertSensor(imported.DeviceNumber, imported, true);
                }
                refreshSensorList();
                if (txtFooterStatus != null)
                {
                    txtFooterStatus.Text = "✅ Sensor übernommen: " + imported.Name + " (ID " + imported.DeviceNumber + ")";
                    txtFooterStatus.Foreground = brush(74, 222, 128);
                    if (dotFooterStatus != null) dotFooterStatus.Fill = brush(34, 197, 94);
                }
            });
        };
        if (btnToggleAntKey != null) btnToggleAntKey.Click += delegate
        {
            isAntKeyVisible = !isAntKeyVisible;
            if (isAntKeyVisible)
            {
                if (txtAntKeyPlain != null && pwdAntKey != null) txtAntKeyPlain.Text = pwdAntKey.Password;
                if (pwdAntKey != null) pwdAntKey.Visibility = Visibility.Collapsed;
                if (txtAntKeyPlain != null) txtAntKeyPlain.Visibility = Visibility.Visible;
                btnToggleAntKey.Content = "🙈";
            }
            else
            {
                if (pwdAntKey != null && txtAntKeyPlain != null) pwdAntKey.Password = txtAntKeyPlain.Text;
                if (txtAntKeyPlain != null) txtAntKeyPlain.Visibility = Visibility.Collapsed;
                if (pwdAntKey != null) pwdAntKey.Visibility = Visibility.Visible;
                btnToggleAntKey.Content = "👁";
            }
        };
        if (btnSaveAntKey != null) btnSaveAntKey.Click += delegate
        {
            string rawKey = isAntKeyVisible
                ? (txtAntKeyPlain != null ? txtAntKeyPlain.Text.Trim() : "")
                : (pwdAntKey != null ? pwdAntKey.Password.Trim() : "");
            if (!TryParseAntNetworkKeyHex(rawKey, out byte[] _))
            {
                MessageBox.Show(win, "Ungültiges Hex-Format. Bitte 8 Bytes (16 Hex-Zeichen, z. B. XX-XX-XX-XX-XX-XX-XX-XX) eingeben.", "ANT+ Network Key", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (SaveSecretFile(AntNetworkKeyFileName, rawKey))
            {
                if (pwdAntKey != null) pwdAntKey.Password = rawKey;
                if (txtAntKeyPlain != null) txtAntKeyPlain.Text = rawKey;
                MessageBox.Show(win, "ANT+ Network Key wurde sicher (DPAPI-verschlüsselt) gespeichert.", "Gespeichert", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
                MessageBox.Show(win, "Fehler beim verschlüsselten Speichern (DPAPI nicht verfügbar).", "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        // GitHub Token Buttons
        if (btnSaveToken != null) btnSaveToken.Click += delegate
        {
            string tok = pwdGitHubToken != null ? pwdGitHubToken.Password.Trim() : "";
            if (SaveSecretFile(GitHubTokenFileName, tok))
            {
                if (pwdGitHubToken != null) pwdGitHubToken.Password = "";
                refreshTokenStatus();
                MessageBox.Show(win, "GitHub-Token verschlüsselt gespeichert.", "Gespeichert", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        };
        if (btnClearToken != null) btnClearToken.Click += delegate
        {
            SaveSecretFile(GitHubTokenFileName, "");
            refreshTokenStatus();
        };

        // Simulator & Monitor Buttons
        if (sldSimBpm != null) sldSimBpm.ValueChanged += delegate
        {
            if (txtSimBpmVal != null) txtSimBpmVal.Text = ((int)sldSimBpm.Value) + " BPM";
        };
        if (btnSimSend != null) btnSimSend.Click += delegate
        {
            int bpm = sldSimBpm != null ? (int)sldSimBpm.Value : 98;
            readFromUi();
            EnsureBridge();
            SensorProfile primary = null;
            if (working.SavedSensors != null)
            {
                for (int si = 0; si < working.SavedSensors.Count; si++)
                {
                    if (working.SavedSensors[si].IsPrimary) { primary = working.SavedSensors[si]; break; }
                }
                if (primary == null && working.SavedSensors.Count > 0) primary = working.SavedSensors[0];
            }
            bool sent = SharedBridge.ProcessSample(new HeartRateSample
            {
                DeviceNumber = primary != null && primary.DeviceNumber > 0 ? primary.DeviceNumber : (ushort)42819,
                SensorName = primary != null ? primary.Name : "Haupt-Sensor",
                SensorSlug = primary != null ? primary.Slug : "primary",
                IsPrimary = true,
                Bpm = bpm,
                Connected = true,
                TimestampUtc = GetUtcNow()
            }, working, true);
            if (txtLiveStatus != null)
                txtLiveStatus.Text = sent ? ("Test-BPM gesendet: " + bpm + " BPM (" + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ")") : "Test-BPM konnte nicht gesendet werden (siehe Log).";
            refreshVarsList();
        };
        if (btnStartMonitor != null) btnStartMonitor.Click += delegate
        {
            bool started = StartMonitor();
            if (txtLiveStatus != null)
                txtLiveStatus.Text = started ? "ANT+ Monitor gestartet." : "ANT+ Monitor konnte nicht gestartet werden (Key/DLL prüfen, siehe Log).";
        };
        if (btnStopMonitor != null) btnStopMonitor.Click += delegate
        {
            StopMonitor();
            if (txtLiveStatus != null) txtLiveStatus.Text = "ANT+ Monitor gestoppt.";
        };

        // Variables Editor
        if (cmbVarCat != null) cmbVarCat.SelectionChanged += delegate { refreshVarsList(); };
        if (txtVarSearch != null) txtVarSearch.TextChanged += delegate { refreshVarsList(); };
        if (listPluginVars != null) listPluginVars.SelectionChanged += delegate
        {
            int si = listPluginVars.SelectedIndex;
            if (si >= 0 && si < visibleVarKeys.Count)
            {
                string k = visibleVarKeys[si];
                if (txtVarSelKey != null) txtVarSelKey.Text = k;
                if (txtVarValue != null) txtVarValue.Text = GetGlobalStringRaw(k);
            }
        };
        if (btnVarReload != null) btnVarReload.Click += delegate { refreshVarsList(); };
        if (btnVarApply != null) btnVarApply.Click += delegate
        {
            if (listPluginVars == null || txtVarValue == null) return;
            int si = listPluginVars.SelectedIndex;
            if (si >= 0 && si < visibleVarKeys.Count) { SetVar(visibleVarKeys[si], txtVarValue.Text); refreshVarsList(); }
        };
        if (btnVarReset != null) btnVarReset.Click += delegate
        {
            if (listPluginVars == null) return;
            int si = listPluginVars.SelectedIndex;
            if (si >= 0 && si < visibleVarKeys.Count)
            {
                string k = visibleVarKeys[si];
                string defVal = "";
                for (int i = 0; i < varMetaList.Length; i++) if (varMetaList[i].Item1 == k) { defVal = varMetaList[i].Item3; break; }
                SetVar(k, defVal);
                if (txtVarValue != null) txtVarValue.Text = defVal;
                refreshVarsList();
            }
        };
        if (btnVarUnset != null) btnVarUnset.Click += delegate
        {
            if (listPluginVars == null) return;
            int si = listPluginVars.SelectedIndex;
            if (si >= 0 && si < visibleVarKeys.Count)
            {
                try { CPH.UnsetGlobalVar(visibleVarKeys[si], true); } catch { }
                refreshVarsList();
            }
        };
        if (btnCustomVarApply != null) btnCustomVarApply.Click += delegate
        {
            string ck = txtCustomVarKey != null ? (txtCustomVarKey.Text ?? "").Trim() : "";
            string cv = txtCustomVarVal != null ? (txtCustomVarVal.Text ?? "") : "";
            if (!string.IsNullOrEmpty(ck)) { SetVar(ck, cv); refreshVarsList(); }
        };

        // Async Update Check
        Action<string> runAsyncCheck = delegate (string chan)
        {
            applyChanVisuals(chan);
            int seq = Interlocked.Increment(ref checkSeq);
            styleUpdateBanner("unknown", "v" + ScriptVersion + " (" + chan.ToUpperInvariant() + ")", UiText("upd_remote_checking", currentUiLang), UiText("upd_status_checking", currentUiLang));
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult res = QueryUpdateInfo(chan);
                if (isWindowClosed || seq != checkSeq) return;
                try
                {
                    win.Dispatcher.Invoke(delegate
                    {
                        if (isWindowClosed) return;
                        if (!res.Success)
                            styleUpdateBanner("unknown", "v" + ScriptVersion + " (" + chan.ToUpperInvariant() + ")", UiText("upd_remote_unknown", currentUiLang), res.ErrorMessage);
                        else if (res.UpdateAvailable)
                            styleUpdateBanner("outdated", "v" + ScriptVersion + " (" + chan.ToUpperInvariant() + ")", UiTextFmt("upd_remote_fmt", currentUiLang, res.DisplayVersion), UiText("upd_status_outdated", currentUiLang));
                        else
                            styleUpdateBanner("ok", "v" + ScriptVersion + " (" + chan.ToUpperInvariant() + ")", UiTextFmt("upd_remote_fmt", currentUiLang, res.DisplayVersion), UiText("upd_status_ok", currentUiLang));
                    });
                }
                catch { }
            });
        };

        if (btnCheckNow != null) btnCheckNow.Click += delegate { runAsyncCheck((rbChanDev != null && rbChanDev.IsChecked == true) ? "dev" : "stable"); };
        if (rbChanDev != null) rbChanDev.Checked += delegate { working.UpdateChannel = "dev"; runAsyncCheck("dev"); };
        if (rbChanStable != null) rbChanStable.Checked += delegate { working.UpdateChannel = "stable"; runAsyncCheck("stable"); };

        Action<string, bool> runAsyncDownload = delegate (string chan, bool allowDowngrade)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateDownloadResult dl = ExecuteUpdateDownload(true, false, chan, allowDowngrade);
                if (isWindowClosed) return;
                try
                {
                    win.Dispatcher.Invoke(delegate
                    {
                        if (isWindowClosed) return;
                        if (!dl.Success)
                        {
                            MessageBox.Show(win, "Download fehlgeschlagen: " + dl.ErrorMessage, "Update", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }
                        readFromUi();
                        SaveSettings(working);
                        MessageBox.Show(win, UiText("upd_dl_ready_msg", currentUiLang), UiText("upd_dl_ready_title", currentUiLang), MessageBoxButton.OK, MessageBoxImage.Information);
                        win.Close();
                    });
                }
                catch { }
            });
        };

        if (btnDlUpdate != null) btnDlUpdate.Click += delegate { runAsyncDownload((rbChanDev != null && rbChanDev.IsChecked == true) ? "dev" : "stable", false); };
        if (btnRollback != null) btnRollback.Click += delegate { runAsyncDownload("stable", true); };
        if (btnOpenUpdDir != null) btnOpenUpdDir.Click += delegate { OpenFolderInExplorer(GetUpdateOutputDirectory()); };

        // System & Folders
        if (btnReloadSettings != null) btnReloadSettings.Click += delegate { working = LoadSettings(true).Clone(); bindToUi(); };
        if (btnOpenGitHub != null) btnOpenGitHub.Click += delegate { try { Process.Start(new ProcessStartInfo(GitHubRepoUrl) { UseShellExecute = true }); } catch { } };
        if (btnOpenPluginDir != null) btnOpenPluginDir.Click += delegate { OpenFolderInExplorer(GetPluginRootDirectory()); };
        if (btnOpenDataDir != null) btnOpenDataDir.Click += delegate { OpenFolderInExplorer(GetDataDirectory()); };
        if (btnOpenBackupsDir != null) btnOpenBackupsDir.Click += delegate { OpenFolderInExplorer(GetSettingsBackupsDirectory()); };
        if (btnMigrate != null) btnMigrate.Click += delegate
        {
            if (HasLegacySettings()) { ApplyLegacySettingsTo(working); SaveSettings(working); bindToUi(); applyGuiLanguage?.Invoke(working.Language); }
            MessageBox.Show(win, UiText("sys_mig_done", currentUiLang), "Migration", MessageBoxButton.OK, MessageBoxImage.Information);
        };

        applyGuiLanguage = delegate (string lang)
        {
            currentUiLang = ResolveGuiLanguage(lang);
            ApplyGuiLanguageToTree(win, currentUiLang);
            applyChanVisuals(working.UpdateChannel);
            refreshTokenStatus();
            refreshSelectedMsgEditor();
            if (txtFooterStatus != null)
                txtFooterStatus.Text = UiTextFmt("status_ready", currentUiLang, FormatChatSafePath(GetSettingsFilePath(), false));
        };

        // Changelog Buttons
        if (btnLogDev != null) btnLogDev.Click += delegate { loadChangelogAsync("dev"); };
        if (btnLogStable != null) btnLogStable.Click += delegate { loadChangelogAsync("stable"); };
        if (btnReloadChangelog != null) btnReloadChangelog.Click += delegate { loadChangelogAsync(activeChangelogMode); };
        if (btnLogOpenGitHub != null) btnLogOpenGitHub.Click += delegate { try { Process.Start(new ProcessStartInfo(GitHubRepoUrl + "/commits/dev") { UseShellExecute = true }); } catch { } };

        // Footer Buttons
        if (btnDefaults != null) btnDefaults.Click += delegate
        {
            working = NormalizeSettings(PluginSettings.CreateDefaults());
            SaveSettings(working);
            lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
            bindToUi();
            applyGuiLanguage(working.Language);
        };
        if (btnCancel != null) btnCancel.Click += delegate { win.Close(); };
        if (btnSave != null) btnSave.Click += delegate
        {
            readFromUi();
            if (SaveSettings(working))
            {
                lastKnownSettingsWriteUtc = HasSettingsFile() ? File.GetLastWriteTimeUtc(GetSettingsFilePath()) : DateTime.MinValue;
                applyGuiLanguage(working.Language);
                if (txtFooterStatus != null)
                {
                    bool isBleAfterSave = string.Equals(working.ConnectionMode, "ble", StringComparison.OrdinalIgnoreCase);
                    string dllInfoAfterSave = "";
                    bool dllsOkAfterSave = isBleAfterSave || AntManagedReflectionTransport.CheckSdkDllsPresent(ResolveLibDirectory(working.LibDirectory), out dllInfoAfterSave);
                    if (!dllsOkAfterSave)
                    {
                        txtFooterStatus.Text = UiTextFmt("status_saved", currentUiLang, "⚠ ANT+ SDK-DLLs (" + dllInfoAfterSave + ")");
                        txtFooterStatus.Foreground = brush(248, 113, 113);
                        if (dotFooterStatus != null) dotFooterStatus.Fill = brush(239, 68, 68);
                    }
                    else
                    {
                        txtFooterStatus.Text = UiTextFmt("status_saved", currentUiLang, FormatChatSafePath(GetSettingsFilePath(), false));
                        txtFooterStatus.Foreground = brush(154, 154, 176);
                        if (dotFooterStatus != null) dotFooterStatus.Fill = brush(34, 197, 94);
                    }
                }
            }
        };

        // 1s Live Refresh Timer
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += delegate
        {
            if (isWindowClosed) return;
            try
            {
                if (HasSettingsFile())
                {
                    DateTime curWrite = File.GetLastWriteTimeUtc(GetSettingsFilePath());
                    if (curWrite != lastKnownSettingsWriteUtc)
                    {
                        lastKnownSettingsWriteUtc = curWrite;
                        working = LoadSettings(true).Clone();
                        bindToUi();
                    }
                }
                if (txtLiveStatus != null)
                {
                    bool antRunning = SharedManager != null && SharedManager.IsRunning;
                    bool bleRunning = SharedBleMonitor != null && SharedBleMonitor.IsRunning;
                    string running = antRunning ? "AKTIV (ANT+)" : (bleRunning ? "AKTIV (BLE)" : "GESTOPPT");
                    string bpmNow = GetGlobalStringRaw(working.VarBpmName);
                    string zoneNow = GetGlobalStringRaw(working.VarZoneName);
                    txtLiveStatus.Text = "Monitor: " + running + "\nPrimary BPM: " + (string.IsNullOrEmpty(bpmNow) ? "--" : bpmNow) + " | Zone: " + (string.IsNullOrEmpty(zoneNow) ? "--" : zoneNow);
                }
                refreshSensorList();
            }
            catch { }
        };
        timer.Start();

        win.Closed += delegate
        {
            isWindowClosed = true;
            timer.Stop();
            lock (GuiLock) { ActiveGuiWindow = null; }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        };

        bindToUi();
        applyGuiLanguage(working.Language);
        selectMainTab(0);
        selectSubTab(0);
        runAsyncCheck(working.UpdateChannel);
        win.Show();
        Dispatcher.Run();
    }

    private static bool ShowEditSensorDialog(Window owner, SensorProfile profile, List<SensorProfile> allSensors)
    {
        if (profile == null) return false;
        Func<byte, byte, byte, SolidColorBrush> brush = (r, g, b) => new SolidColorBrush(Color.FromRgb(r, g, b));

        var dlg = new Window
        {
            Title = "Sensor bearbeiten — " + profile.Name,
            Width = 420,
            Height = 290,
            Background = brush(19, 19, 25),
            Foreground = brush(240, 240, 248),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = owner
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Sensorname:", Foreground = brush(180, 180, 200), Margin = new Thickness(0, 0, 0, 4) });
        var txtName = new TextBox
        {
            Text = profile.Name ?? "",
            Background = brush(23, 23, 30),
            Foreground = brush(240, 240, 248),
            BorderBrush = brush(58, 58, 76),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(txtName);

        root.Children.Add(new TextBlock { Text = "Sensor-ID (0 = Wildcard, sonst 1–65535):", Foreground = brush(180, 180, 200), Margin = new Thickness(0, 0, 0, 4) });
        var txtId = new TextBox
        {
            Text = profile.DeviceNumber.ToString(CultureInfo.InvariantCulture),
            Background = brush(23, 23, 30),
            Foreground = brush(240, 240, 248),
            BorderBrush = brush(58, 58, 76),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(txtId);

        var chkAuto = new CheckBox
        {
            Content = "Beim Start automatisch verbinden (Auto-Connect)",
            IsChecked = profile.AutoConnect,
            Foreground = brush(220, 220, 235),
            Margin = new Thickness(0, 0, 0, 18)
        };
        root.Children.Add(chkAuto);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnCancel = new Button
        {
            Content = "Abbrechen",
            Background = brush(42, 42, 56),
            Foreground = brush(230, 230, 242),
            BorderBrush = brush(66, 66, 86),
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var btnOk = new Button
        {
            Content = "Speichern",
            Background = brush(145, 70, 255),
            Foreground = Brushes.White,
            BorderBrush = brush(145, 70, 255),
            Padding = new Thickness(16, 7, 16, 7)
        };
        btnRow.Children.Add(btnCancel);
        btnRow.Children.Add(btnOk);
        root.Children.Add(btnRow);
        dlg.Content = root;

        bool saved = false;
        btnCancel.Click += delegate { dlg.Close(); };
        btnOk.Click += delegate
        {
            string newName = (txtName.Text ?? "").Trim();
            if (string.IsNullOrEmpty(newName))
            {
                MessageBox.Show(dlg, "Bitte gib einen Sensornamen ein.", "Sensor bearbeiten", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!ushort.TryParse((txtId.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort newId))
            {
                MessageBox.Show(dlg, "Ungültige Sensor-ID. Bitte eine Zahl zwischen 0 und 65535 eingeben.", "Sensor bearbeiten", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            profile.Name = newName;
            profile.DeviceNumber = newId;
            profile.AutoConnect = chkAuto.IsChecked == true;
            saved = true;
            dlg.Close();
        };

        dlg.ShowDialog();
        return saved;
    }

    private void ShowScanSensorsDialog(Window owner, PluginSettings working, bool isBleMode, Action<SensorProfile> onImport)
    {
        Func<byte, byte, byte, SolidColorBrush> brush = (r, g, b) => new SolidColorBrush(Color.FromRgb(r, g, b));

        var dlg = new Window
        {
            Title = isBleMode ? "Bluetooth LE Sensoren suchen" : "ANT+ Sensoren scannen",
            Width = 540,
            Height = 430,
            Background = brush(19, 19, 25),
            Foreground = brush(240, 240, 248),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = owner
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        var txtStatus = new TextBlock
        {
            Text = isBleMode
                ? "Gekoppelte Windows-BLE-Herzfrequenz-Sensoren werden gesucht..."
                : "🔍 Scanne nach ANT+ Herzfrequenz-Sensoren (Brustgurt anlegen)...",
            Foreground = brush(96, 165, 250),
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(txtStatus);

        var listFound = new ListBox
        {
            Height = 190,
            Background = brush(23, 23, 30),
            Foreground = brush(240, 240, 248),
            BorderBrush = brush(50, 50, 66),
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(listFound);

        root.Children.Add(new TextBlock { Text = "Name für die Übernahme (optional anpassen):", Foreground = brush(180, 180, 200), Margin = new Thickness(0, 0, 0, 4) });
        var txtImportName = new TextBox
        {
            Text = "",
            Background = brush(23, 23, 30),
            Foreground = brush(240, 240, 248),
            BorderBrush = brush(58, 58, 76),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 14)
        };
        root.Children.Add(txtImportName);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnRescan = new Button
        {
            Content = "🔄 Neu suchen",
            Background = brush(42, 42, 56),
            Foreground = brush(230, 230, 242),
            BorderBrush = brush(66, 66, 86),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var btnImport = new Button
        {
            Content = "✅ Übernehmen",
            Background = brush(34, 197, 94),
            Foreground = Brushes.White,
            BorderBrush = brush(34, 197, 94),
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var btnClose = new Button
        {
            Content = "Schließen",
            Background = brush(42, 42, 56),
            Foreground = brush(230, 230, 242),
            BorderBrush = brush(66, 66, 86),
            Padding = new Thickness(14, 7, 14, 7)
        };
        btnRow.Children.Add(btnRescan);
        btnRow.Children.Add(btnImport);
        btnRow.Children.Add(btnClose);
        root.Children.Add(btnRow);
        dlg.Content = root;

        var currentItems = new List<ScanDiscoveredSensor>();
        ushort lastSelectedId = 0;

        Func<ushort, bool> isAlreadySaved = delegate (ushort devId)
        {
            for (int i = 0; i < working.SavedSensors.Count; i++)
                if (working.SavedSensors[i].DeviceNumber == devId) return true;
            return false;
        };

        Action refreshFoundList = delegate
        {
            var snap = new List<ScanDiscoveredSensor>();
            lock (StateLock)
            {
                foreach (var kv in ScanDiscoveredSensors)
                    snap.Add(kv.Value);
            }
            snap.Sort((a, b) => a.DeviceNumber.CompareTo(b.DeviceNumber));

            ushort prevSelId = 0;
            if (listFound.SelectedIndex >= 0 && listFound.SelectedIndex < currentItems.Count)
                prevSelId = currentItems[listFound.SelectedIndex].DeviceNumber;

            currentItems = snap;
            listFound.Items.Clear();
            int newSelIdx = -1;
            for (int i = 0; i < currentItems.Count; i++)
            {
                ScanDiscoveredSensor s = currentItems[i];
                string bpmPart = s.LastBpm > 0 ? ("  •  " + s.LastBpm + " BPM") : "";
                string savedTag = isAlreadySaved(s.DeviceNumber) ? "  [Bereits gespeichert]" : "";
                listFound.Items.Add(s.Name + "  (ID: " + s.DeviceNumber + ")" + bpmPart + savedTag);
                if (s.DeviceNumber == prevSelId) newSelIdx = i;
            }
            if (newSelIdx >= 0) listFound.SelectedIndex = newSelIdx;

            if (currentItems.Count == 0)
            {
                txtStatus.Text = isBleMode
                    ? "Kein gekoppelter BLE-Herzfrequenz-Sensor gefunden (erst in Windows Bluetooth koppeln)."
                    : "🔍 Scanne nach ANT+ Sensoren... (Brustgurt anlegen & kurz warten)";
                txtStatus.Foreground = isBleMode ? brush(248, 113, 113) : brush(96, 165, 250);
            }
            else
            {
                txtStatus.Text = "✅ " + currentItems.Count + " Sensor(en) gefunden — auswählen, ggf. umbenennen & 'Übernehmen' klicken.";
                txtStatus.Foreground = brush(74, 222, 128);
            }
        };

        Action runBleScan = delegate
        {
            List<BleHeartRateMonitor.BleDeviceInfo> bleDevs = BleHeartRateMonitor.EnumerateHeartRateDevices();
            lock (StateLock)
            {
                ScanDiscoveredSensors.Clear();
                for (int i = 0; i < bleDevs.Count; i++)
                {
                    ScanDiscoveredSensors[bleDevs[i].DeviceId] = new ScanDiscoveredSensor
                    {
                        DeviceNumber = bleDevs[i].DeviceId,
                        Name = bleDevs[i].Name,
                        Mode = "ble",
                        LastBpm = 0,
                        DevicePath = bleDevs[i].Path,
                        LastSeenUtc = DateTime.UtcNow
                    };
                }
            }
            refreshFoundList();
        };

        listFound.SelectionChanged += delegate
        {
            int idx = listFound.SelectedIndex;
            if (idx >= 0 && idx < currentItems.Count)
            {
                ScanDiscoveredSensor sel = currentItems[idx];
                if (sel.DeviceNumber != lastSelectedId)
                {
                    lastSelectedId = sel.DeviceNumber;
                    txtImportName.Text = sel.Name;
                }
            }
        };

        btnImport.Click += delegate
        {
            int idx = listFound.SelectedIndex;
            if (idx < 0 || idx >= currentItems.Count)
            {
                MessageBox.Show(dlg, "Bitte zuerst einen gefundenen Sensor aus der Liste auswählen.", "Sensor übernehmen", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            ScanDiscoveredSensor sel = currentItems[idx];
            if (isAlreadySaved(sel.DeviceNumber))
            {
                MessageBox.Show(dlg, "Dieser Sensor (ID " + sel.DeviceNumber + ") ist bereits gespeichert.", "Sensor übernehmen", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string chosenName = (txtImportName.Text ?? "").Trim();
            if (string.IsNullOrEmpty(chosenName)) chosenName = sel.Name;
            var profile = new SensorProfile
            {
                Name = chosenName,
                Slug = MakeUniqueSlug(chosenName, working.SavedSensors, null),
                DeviceNumber = sel.DeviceNumber,
                TransmissionType = 0,
                AutoConnect = true,
                IsPrimary = working.SavedSensors.Count == 0
            };
            if (onImport != null) onImport(profile);
            refreshFoundList();
        };

        btnRescan.Click += delegate
        {
            if (isBleMode)
            {
                runBleScan();
            }
            else
            {
                lock (StateLock) { ScanDiscoveredSensors.Clear(); }
                if (SharedManager != null)
                {
                    SharedManager.StopScan();
                    SharedManager.StartScan();
                }
                refreshFoundList();
            }
        };

        btnClose.Click += delegate { dlg.Close(); };

        var scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        if (isBleMode)
        {
            runBleScan();
        }
        else
        {
            lock (StateLock) { ScanDiscoveredSensors.Clear(); }
            if (SharedManager != null && !SharedManager.StartScan())
            {
                txtStatus.Text = "⚠ Scan-Kanal konnte nicht geöffnet werden (alle ANT+ Kanäle belegt oder USB-Stick getrennt).";
                txtStatus.Foreground = brush(248, 113, 113);
            }
            scanTimer.Tick += delegate { refreshFoundList(); };
            scanTimer.Start();
            refreshFoundList();
        }

        dlg.Closed += delegate
        {
            scanTimer.Stop();
            if (!isBleMode && SharedManager != null && SharedManager.IsScanning)
                SharedManager.StopScan();
        };

        dlg.ShowDialog();
    }

    private static ImageSource CreatePluginWindowIcon()
    {
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(28, 28, 38));
            bg.Freeze();
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(145, 70, 255)), 2.2);
            dc.DrawRoundedRectangle(bg, pen, new Rect(2, 2, 28, 28), 6, 6);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(239, 68, 68)), null, new Point(16, 16), 6, 6);
        }
        var bmp = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private static string BuildSettingsXaml()
    {
        return @"<Window xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Title=""Heart Rate Settings"" Width=""980"" Height=""710"" MinWidth=""860"" MinHeight=""620""
        WindowStartupLocation=""CenterScreen""
        Background=""#1C1C23"" Foreground=""#F0F0F8"" FontFamily=""Segoe UI"" FontSize=""13""
        UseLayoutRounding=""True"" SnapsToDevicePixels=""True"">
  <Window.Resources>
    <SolidColorBrush x:Key=""BgWindow"" Color=""#1C1C23""/>
    <SolidColorBrush x:Key=""BgHeader"" Color=""#16161C""/>
    <SolidColorBrush x:Key=""BgNav"" Color=""#191920""/>
    <SolidColorBrush x:Key=""BgCard"" Color=""#23232D""/>
    <SolidColorBrush x:Key=""BgInput"" Color=""#17171E""/>
    <SolidColorBrush x:Key=""BorderSubtle"" Color=""#323242""/>
    <SolidColorBrush x:Key=""BorderInput"" Color=""#3A3A4C""/>
    <SolidColorBrush x:Key=""TextPrimary"" Color=""#F0F0F8""/>
    <SolidColorBrush x:Key=""TextMuted"" Color=""#9A9AB0""/>

    <Style x:Key=""CardStyle"" TargetType=""Border"">
      <Setter Property=""Background"" Value=""{StaticResource BgCard}""/>
      <Setter Property=""BorderBrush"" Value=""{StaticResource BorderSubtle}""/>
      <Setter Property=""BorderThickness"" Value=""1""/>
      <Setter Property=""CornerRadius"" Value=""8""/>
      <Setter Property=""Padding"" Value=""16,14""/>
    </Style>
    <Style x:Key=""CardTitleStyle"" TargetType=""TextBlock"">
      <Setter Property=""Foreground"" Value=""#D7C2FF""/>
      <Setter Property=""FontWeight"" Value=""Bold""/>
      <Setter Property=""FontSize"" Value=""12.5""/>
      <Setter Property=""Margin"" Value=""0,0,0,8""/>
    </Style>
    <Style x:Key=""HintStyle"" TargetType=""TextBlock"">
      <Setter Property=""Foreground"" Value=""{StaticResource TextMuted}""/>
      <Setter Property=""FontSize"" Value=""11.5""/>
      <Setter Property=""TextWrapping"" Value=""Wrap""/>
    </Style>
    <Style x:Key=""DarkTextBox"" TargetType=""TextBox"">
      <Setter Property=""Background"" Value=""{StaticResource BgInput}""/>
      <Setter Property=""Foreground"" Value=""{StaticResource TextPrimary}""/>
      <Setter Property=""CaretBrush"" Value=""#A970FF""/>
      <Setter Property=""BorderBrush"" Value=""{StaticResource BorderInput}""/>
      <Setter Property=""BorderThickness"" Value=""1""/>
      <Setter Property=""Padding"" Value=""8,6""/>
      <Setter Property=""MinHeight"" Value=""32""/>
      <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""TextBox"">
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""5"">
              <ScrollViewer x:Name=""PART_ContentHost"" Margin=""0""/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsFocused"" Value=""True""><Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#9146FF""/></Trigger>
              <Trigger Property=""IsEnabled"" Value=""False""><Setter TargetName=""bd"" Property=""Opacity"" Value=""0.45""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""DarkPasswordBox"" TargetType=""PasswordBox"">
      <Setter Property=""Background"" Value=""{StaticResource BgInput}""/>
      <Setter Property=""Foreground"" Value=""{StaticResource TextPrimary}""/>
      <Setter Property=""CaretBrush"" Value=""#A970FF""/>
      <Setter Property=""BorderBrush"" Value=""{StaticResource BorderInput}""/>
      <Setter Property=""BorderThickness"" Value=""1""/>
      <Setter Property=""Padding"" Value=""8,6""/>
      <Setter Property=""MinHeight"" Value=""32""/>
      <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""PasswordBox"">
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""5"">
              <ScrollViewer x:Name=""PART_ContentHost"" Margin=""0""/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsFocused"" Value=""True""><Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#9146FF""/></Trigger>
              <Trigger Property=""IsEnabled"" Value=""False""><Setter TargetName=""bd"" Property=""Opacity"" Value=""0.45""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""DarkButton"" TargetType=""Button"">
      <Setter Property=""Background"" Value=""#272733""/>
      <Setter Property=""Foreground"" Value=""#E8E8F4""/>
      <Setter Property=""BorderBrush"" Value=""#3C3C4E""/>
      <Setter Property=""BorderThickness"" Value=""1""/>
      <Setter Property=""Padding"" Value=""14,7""/>
      <Setter Property=""FontWeight"" Value=""SemiBold""/>
      <Setter Property=""FontSize"" Value=""12.5""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""Button"">
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""6"" Padding=""{TemplateBinding Padding}"">
              <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""bd"" Property=""Background"" Value=""#333344""/></Trigger>
              <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""bd"" Property=""Opacity"" Value=""0.85""/></Trigger>
              <Trigger Property=""IsEnabled"" Value=""False""><Setter TargetName=""bd"" Property=""Opacity"" Value=""0.45""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""PrimaryButton"" TargetType=""Button"" BasedOn=""{StaticResource DarkButton}"">
      <Setter Property=""Background"" Value=""#9146FF""/>
      <Setter Property=""BorderBrush"" Value=""#A970FF""/>
      <Setter Property=""Foreground"" Value=""#FFFFFF""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""Button"">
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""1"" CornerRadius=""6"" Padding=""{TemplateBinding Padding}"">
              <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""bd"" Property=""Background"" Value=""#A970FF""/></Trigger>
              <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""bd"" Property=""Background"" Value=""#772CE8""/></Trigger>
              <Trigger Property=""IsEnabled"" Value=""False""><Setter TargetName=""bd"" Property=""Opacity"" Value=""0.45""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""GreenButton"" TargetType=""Button"" BasedOn=""{StaticResource DarkButton}"">
      <Setter Property=""Background"" Value=""#143222""/>
      <Setter Property=""BorderBrush"" Value=""#22C55E""/>
      <Setter Property=""Foreground"" Value=""#86EFAC""/>
    </Style>
    <Style x:Key=""AmberButton"" TargetType=""Button"" BasedOn=""{StaticResource DarkButton}"">
      <Setter Property=""Background"" Value=""#2E2414""/>
      <Setter Property=""BorderBrush"" Value=""#F59E0B""/>
      <Setter Property=""Foreground"" Value=""#FCD34D""/>
    </Style>
    <Style x:Key=""DangerButton"" TargetType=""Button"" BasedOn=""{StaticResource DarkButton}"">
      <Setter Property=""Background"" Value=""#331A1D""/>
      <Setter Property=""BorderBrush"" Value=""#EF4444""/>
      <Setter Property=""Foreground"" Value=""#FCA5A5""/>
    </Style>
    <Style x:Key=""NavButton"" TargetType=""Button"">
      <Setter Property=""Background"" Value=""Transparent""/>
      <Setter Property=""Foreground"" Value=""#9A9AB0""/>
      <Setter Property=""BorderThickness"" Value=""0,0,0,2""/>
      <Setter Property=""BorderBrush"" Value=""Transparent""/>
      <Setter Property=""Padding"" Value=""14,10""/>
      <Setter Property=""FontSize"" Value=""13""/>
      <Setter Property=""FontWeight"" Value=""Medium""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""Button"">
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" Padding=""{TemplateBinding Padding}"">
              <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""bd"" Property=""Background"" Value=""#22222C""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""PurpleSlider"" TargetType=""Slider"">
      <Setter Property=""Minimum"" Value=""45""/>
      <Setter Property=""Maximum"" Value=""195""/>
      <Setter Property=""Height"" Value=""22""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""Slider"">
            <Grid VerticalAlignment=""Center"">
              <Border Height=""8"" CornerRadius=""4"" Background=""#15151C"" BorderBrush=""#2E2E3D"" BorderThickness=""1""/>
              <Track x:Name=""PART_Track"">
                <Track.DecreaseRepeatButton>
                  <RepeatButton Command=""Slider.DecreaseLarge"" Focusable=""False"">
                    <RepeatButton.Template>
                      <ControlTemplate TargetType=""RepeatButton"">
                        <Border Height=""8"" CornerRadius=""4,0,0,4"">
                          <Border.Background>
                            <LinearGradientBrush StartPoint=""0,0"" EndPoint=""1,0"">
                              <GradientStop Color=""#772CE8"" Offset=""0""/>
                              <GradientStop Color=""#A970FF"" Offset=""1""/>
                            </LinearGradientBrush>
                          </Border.Background>
                        </Border>
                      </ControlTemplate>
                    </RepeatButton.Template>
                  </RepeatButton>
                </Track.DecreaseRepeatButton>
                <Track.IncreaseRepeatButton>
                  <RepeatButton Command=""Slider.IncreaseLarge"" Focusable=""False"">
                    <RepeatButton.Template>
                      <ControlTemplate TargetType=""RepeatButton""><Border Height=""8"" Background=""Transparent""/></ControlTemplate>
                    </RepeatButton.Template>
                  </RepeatButton>
                </Track.IncreaseRepeatButton>
                <Track.Thumb>
                  <Thumb Width=""16"" Height=""16"">
                    <Thumb.Template>
                      <ControlTemplate TargetType=""Thumb""><Ellipse Fill=""#A970FF"" Stroke=""#FFFFFF"" StrokeThickness=""1.5""/></ControlTemplate>
                    </Thumb.Template>
                  </Thumb>
                </Track.Thumb>
              </Track>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""DarkCheckBox"" TargetType=""CheckBox"">
      <Setter Property=""Foreground"" Value=""#E0E0F0""/>
      <Setter Property=""FontSize"" Value=""13""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""CheckBox"">
            <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
              <Border x:Name=""box"" Width=""17"" Height=""17"" CornerRadius=""4"" Background=""#16161D"" BorderBrush=""#52526B"" BorderThickness=""1.5"" Margin=""0,0,9,0"" VerticalAlignment=""Center"">
                <TextBlock x:Name=""chk"" Text=""✓"" Foreground=""#FFFFFF"" FontSize=""11"" FontWeight=""Bold"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Visibility=""Collapsed""/>
              </Border>
              <ContentPresenter VerticalAlignment=""Center""/>
            </StackPanel>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsChecked"" Value=""True"">
                <Setter TargetName=""box"" Property=""Background"" Value=""#9146FF""/>
                <Setter TargetName=""box"" Property=""BorderBrush"" Value=""#A970FF""/>
                <Setter TargetName=""chk"" Property=""Visibility"" Value=""Visible""/>
              </Trigger>
              <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""box"" Property=""BorderBrush"" Value=""#A970FF""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""DarkRadio"" TargetType=""RadioButton"">
      <Setter Property=""Foreground"" Value=""#F0F0F8""/>
      <Setter Property=""FontWeight"" Value=""SemiBold""/>
      <Setter Property=""FontSize"" Value=""13""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""RadioButton"">
            <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
              <Border x:Name=""outer"" Width=""16"" Height=""16"" CornerRadius=""8"" Background=""#16161D"" BorderBrush=""#6A6A84"" BorderThickness=""2"" Margin=""0,0,9,0"" VerticalAlignment=""Center"">
                <Ellipse x:Name=""dot"" Width=""7"" Height=""7"" Fill=""#A970FF"" Visibility=""Collapsed""/>
              </Border>
              <ContentPresenter VerticalAlignment=""Center""/>
            </StackPanel>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsChecked"" Value=""True"">
                <Setter TargetName=""outer"" Property=""BorderBrush"" Value=""#A970FF""/>
                <Setter TargetName=""dot"" Property=""Visibility"" Value=""Visible""/>
              </Trigger>
              <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""outer"" Property=""BorderBrush"" Value=""#A970FF""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType=""ComboBoxItem"">
      <Setter Property=""Background"" Value=""#1C1C23""/>
      <Setter Property=""Foreground"" Value=""#F0F0F8""/>
      <Setter Property=""Padding"" Value=""10,6""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""ComboBoxItem"">
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" Padding=""{TemplateBinding Padding}""><ContentPresenter/></Border>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsHighlighted"" Value=""True""><Setter TargetName=""bd"" Property=""Background"" Value=""#3A285C""/></Trigger>
              <Trigger Property=""IsSelected"" Value=""True""><Setter TargetName=""bd"" Property=""Background"" Value=""#4D3182""/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key=""DarkComboBox"" TargetType=""ComboBox"">
      <Setter Property=""MinHeight"" Value=""32""/>
      <Setter Property=""Background"" Value=""#17171E""/>
      <Setter Property=""Foreground"" Value=""#F0F0F8""/>
      <Setter Property=""BorderBrush"" Value=""#3A3A4C""/>
      <Setter Property=""BorderThickness"" Value=""1""/>
      <Setter Property=""Padding"" Value=""10,5""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""ComboBox"">
            <Grid MinHeight=""32"">
              <ToggleButton x:Name=""ToggleButton"" Focusable=""False"" IsChecked=""{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"" ClickMode=""Press"">
                <ToggleButton.Template>
                  <ControlTemplate TargetType=""ToggleButton"">
                    <Border x:Name=""bd"" MinHeight=""30"" Background=""#17171E"" BorderBrush=""#3A3A4C"" BorderThickness=""1"" CornerRadius=""5"">
                      <Grid>
                        <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""28""/></Grid.ColumnDefinitions>
                        <TextBlock Grid.Column=""1"" Text=""▾"" Foreground=""#A8A8C0"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"" FontSize=""12""/>
                      </Grid>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#9146FF""/></Trigger>
                      <Trigger Property=""IsChecked"" Value=""True""><Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#9146FF""/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </ToggleButton.Template>
              </ToggleButton>
              <ContentPresenter IsHitTestVisible=""False"" Content=""{TemplateBinding SelectionBoxItem}"" ContentTemplate=""{TemplateBinding SelectionBoxItemTemplate}"" Margin=""10,4,26,4"" VerticalAlignment=""Center"" HorizontalAlignment=""Left""/>
              <Popup IsOpen=""{TemplateBinding IsDropDownOpen}"" Placement=""Bottom"" AllowsTransparency=""True"" Focusable=""False"" PopupAnimation=""Slide"">
                <Border MinWidth=""{TemplateBinding ActualWidth}"" MaxHeight=""240"" Background=""#1C1C23"" BorderBrush=""#52526B"" BorderThickness=""1"" CornerRadius=""6"" Margin=""0,2,0,0"" Padding=""2"">
                  <ScrollViewer VerticalScrollBarVisibility=""Auto""><ItemsPresenter/></ScrollViewer>
                </Border>
              </Popup>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType=""ListBoxItem"">
      <Setter Property=""Foreground"" Value=""#D4D4E4""/>
      <Setter Property=""Padding"" Value=""8,6""/>
      <Setter Property=""Cursor"" Value=""Hand""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""ListBoxItem"">
            <Border x:Name=""bd"" Background=""Transparent"" CornerRadius=""4"" Padding=""{TemplateBinding Padding}"" Margin=""0,1""><ContentPresenter/></Border>
            <ControlTemplate.Triggers>
              <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""bd"" Property=""Background"" Value=""#282836""/></Trigger>
              <Trigger Property=""IsSelected"" Value=""True"">
                <Setter TargetName=""bd"" Property=""Background"" Value=""#3A285C""/>
                <Setter Property=""Foreground"" Value=""#FFFFFF""/>
                <Setter Property=""FontWeight"" Value=""SemiBold""/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType=""ScrollBar"">
      <Setter Property=""Width"" Value=""8""/>
      <Setter Property=""MinWidth"" Value=""8""/>
      <Setter Property=""Background"" Value=""#15151C""/>
      <Setter Property=""Template"">
        <Setter.Value>
          <ControlTemplate TargetType=""ScrollBar"">
            <Border Background=""#15151C"" CornerRadius=""4"" Margin=""2,0,0,0"">
              <Track x:Name=""PART_Track"" IsDirectionReversed=""True"">
                <Track.Thumb>
                  <Thumb>
                    <Thumb.Template>
                      <ControlTemplate TargetType=""Thumb"">
                        <Border x:Name=""thumbBd"" Background=""#3A3A4E"" CornerRadius=""4""/>
                        <ControlTemplate.Triggers>
                          <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""thumbBd"" Property=""Background"" Value=""#9146FF""/></Trigger>
                        </ControlTemplate.Triggers>
                      </ControlTemplate>
                    </Thumb.Template>
                  </Thumb>
                </Track.Thumb>
              </Track>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <DockPanel LastChildFill=""True"">
    <!-- Header -->
    <Border DockPanel.Dock=""Top"" Background=""{StaticResource BgHeader}"" BorderBrush=""{StaticResource BorderSubtle}"" BorderThickness=""0,0,0,1"" Padding=""16,12"">
      <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
        <TextBlock Text=""❤️ Heart Rate Settings"" Tag=""i18n:hdr_title"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#F5F5FF"" VerticalAlignment=""Center""/>
        <Border Background=""#2E2248"" BorderBrush=""#6B3FA0"" BorderThickness=""1"" CornerRadius=""10"" Padding=""8,2"" Margin=""10,0,0,0"">
          <TextBlock x:Name=""TxtVerBadge"" Text=""v1.0.0-dev"" Foreground=""#C49BFF"" FontSize=""11"" FontWeight=""SemiBold""/>
        </Border>
        <Border x:Name=""BdChanBadge"" Background=""#3A2B12"" BorderBrush=""#B47409"" BorderThickness=""1"" CornerRadius=""10"" Padding=""8,2"" Margin=""6,0,0,0"">
          <TextBlock x:Name=""TxtChanBadge"" Text=""CHANNEL: DEV"" Foreground=""#FBBF24"" FontSize=""11"" FontWeight=""Bold""/>
        </Border>
      </StackPanel>
    </Border>
    <!-- Horizontal Top Navigation -->
    <Border DockPanel.Dock=""Top"" Background=""{StaticResource BgNav}"" BorderBrush=""{StaticResource BorderSubtle}"" BorderThickness=""0,0,0,1"" Padding=""12,0"">
      <StackPanel Orientation=""Horizontal"">
        <Button x:Name=""NavBtn0"" Content=""1. Sensor &amp; Zonen"" Tag=""i18n:nav_0"" Style=""{StaticResource NavButton}""/>
        <Button x:Name=""NavBtn1"" Content=""2. Sprache &amp; Texte"" Tag=""i18n:nav_1"" Style=""{StaticResource NavButton}""/>
        <Button x:Name=""NavBtn2"" Content=""3. Update &amp; Kanal"" Tag=""i18n:nav_2"" Style=""{StaticResource NavButton}""/>
        <Button x:Name=""NavBtn3"" Content=""4. System &amp; Status"" Tag=""i18n:nav_3"" Style=""{StaticResource NavButton}""/>
        <Button x:Name=""NavBtn4"" Content=""5. Changelog"" Tag=""i18n:nav_4"" Style=""{StaticResource NavButton}""/>
      </StackPanel>
    </Border>
    <!-- Footer -->
    <Border DockPanel.Dock=""Bottom"" Background=""{StaticResource BgHeader}"" BorderBrush=""{StaticResource BorderSubtle}"" BorderThickness=""0,1,0,0"" Padding=""16,10"">
      <DockPanel LastChildFill=""False"">
        <StackPanel DockPanel.Dock=""Left"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
          <Ellipse x:Name=""DotFooterStatus"" Width=""8"" Height=""8"" Fill=""#22C55E"" Margin=""0,0,8,0""/>
          <TextBlock x:Name=""TxtFooterStatus"" Text=""Bereit  •  .\plugins\sbot_heartrate\data\settings.json"" Foreground=""#9A9AB0"" FontSize=""12""/>
        </StackPanel>
        <StackPanel DockPanel.Dock=""Right"" Orientation=""Horizontal"">
          <Button x:Name=""BtnDefaults"" Content=""↺ Standardwerte"" Tag=""i18n:btn_defaults"" Style=""{StaticResource DarkButton}"" Margin=""0,0,8,0"" MinWidth=""125""/>
          <Button x:Name=""BtnCancel"" Content=""Schließen"" Tag=""i18n:btn_close"" Style=""{StaticResource DarkButton}"" Margin=""0,0,8,0""/>
          <Button x:Name=""BtnSave"" Content=""💾 Speichern"" Tag=""i18n:btn_save"" Style=""{StaticResource PrimaryButton}"" MinWidth=""125""/>
        </StackPanel>
      </DockPanel>
    </Border>
    <!-- Main Content -->
    <Grid Margin=""16"">
      <!-- TAB 1: Sensor & Zonen -->
      <Grid x:Name=""TabPanel0"">
        <Grid.RowDefinitions>
          <RowDefinition Height=""Auto""/>
          <RowDefinition Height=""12""/>
          <RowDefinition Height=""*""/>
        </Grid.RowDefinitions>
        <WrapPanel Grid.Row=""0"">
          <Button x:Name=""Tab1SubBtn0"" Content=""❤️ Sensoren &amp; ANT+"" Tag=""i18n:subtab_sensors"" Style=""{StaticResource DarkButton}"" Padding=""14,6"" Margin=""0,0,8,0""/>
          <Button x:Name=""Tab1SubBtn1"" Content=""⚡ Zonen &amp; Alerts"" Tag=""i18n:subtab_zones"" Style=""{StaticResource DarkButton}"" Padding=""14,6"" Margin=""0,0,8,0""/>
          <Button x:Name=""Tab1SubBtn2"" Content=""🧪 Live-Simulator"" Tag=""i18n:subtab_sim"" Style=""{StaticResource DarkButton}"" Padding=""14,6"" Margin=""0,0,8,0""/>
          <Button x:Name=""Tab1SubBtn3"" Content=""🔧 Erweitert (Variablen)"" Tag=""i18n:subtab_vars"" Style=""{StaticResource DarkButton}"" Padding=""14,6""/>
        </WrapPanel>
        <!-- Sub-Tab 1.0: Sensoren & ANT+ -->
        <ScrollViewer x:Name=""Tab1SubPanel0"" Grid.Row=""2"" VerticalScrollBarVisibility=""Auto"">
          <Grid>
            <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""14""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
            <Border Grid.Column=""0"" Style=""{StaticResource CardStyle}"">
              <StackPanel>
                <TextBlock Text=""❤️ GESPEICHERTE ANT+ SENSOREN (BIS ZU 8)"" Tag=""i18n:t1_sensors_title"" Style=""{StaticResource CardTitleStyle}""/>
                <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,10""/>
                <ListBox x:Name=""ListSensors"" Height=""180"" Background=""#17171E"" Foreground=""#F0F0F8"" BorderBrush=""#323242"" Margin=""0,0,0,10""/>
                <WrapPanel Margin=""0,0,0,10"">
                  <Button x:Name=""BtnScanSensor"" Content=""+ Scannen"" Tag=""i18n:t1_btn_scan"" Style=""{StaticResource PrimaryButton}"" Margin=""0,0,6,6""/>
                  <Button x:Name=""BtnConnSensor"" Content=""Verbinden"" Tag=""i18n:t1_btn_conn"" Style=""{StaticResource GreenButton}"" Margin=""0,0,6,6""/>
                  <Button x:Name=""BtnDiscSensor"" Content=""Trennen"" Tag=""i18n:t1_btn_disc"" Style=""{StaticResource DarkButton}"" Margin=""0,0,6,6""/>
                  <Button x:Name=""BtnPrimarySensor"" Content=""★ Primary"" Tag=""i18n:t1_btn_primary"" Style=""{StaticResource AmberButton}"" Margin=""0,0,6,6""/>
                  <Button x:Name=""BtnEditSensor"" Content=""✎ Bearbeiten"" Tag=""i18n:t1_btn_edit"" Style=""{StaticResource DarkButton}"" Margin=""0,0,6,6""/>
                  <Button x:Name=""BtnDelSensor"" Content=""Löschen"" Tag=""i18n:t1_btn_del"" Style=""{StaticResource DangerButton}"" Margin=""0,0,0,6""/>
                </WrapPanel>
                <TextBlock Text=""Neuen Sensor manuell anlegen (Name / ANT+ ID):"" Tag=""i18n:t1_add_lbl"" Style=""{StaticResource HintStyle}"" Margin=""0,4,0,6""/>
                <StackPanel Orientation=""Horizontal"">
                  <TextBox x:Name=""TxtNewSensorName"" Width=""155"" Style=""{StaticResource DarkTextBox}"" Margin=""0,0,6,0""/>
                  <TextBox x:Name=""TxtNewSensorId"" Width=""90"" Style=""{StaticResource DarkTextBox}"" Margin=""0,0,6,0""/>
                  <Button x:Name=""BtnAddSensor"" Content=""Hinzufügen"" Tag=""i18n:t1_btn_add"" Style=""{StaticResource DarkButton}""/>
                </StackPanel>
              </StackPanel>
            </Border>
            <Border Grid.Column=""2"" Style=""{StaticResource CardStyle}"">
              <StackPanel>
                <TextBlock Text=""📡 VERBINDUNG, ANT+ / BLUETOOTH LE &amp; BRIDGE"" Tag=""i18n:t1_conn_title"" Style=""{StaticResource CardTitleStyle}""/>
                <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,10""/>
                <TextBlock Text=""Verbindungsmodus:"" Tag=""i18n:t1_mode_lbl"" Style=""{StaticResource HintStyle}""/>
                <ComboBox x:Name=""CmbConnectionMode"" Margin=""0,3,0,8""/>
                <TextBlock x:Name=""TxtDllStatus"" Text=""SDK-DLLs: prüfe..."" Style=""{StaticResource HintStyle}"" Margin=""0,0,0,10""/>
                <TextBlock Text=""USB-Stick Index:"" Tag=""i18n:t1_usb_lbl"" Style=""{StaticResource HintStyle}""/>
                <TextBox x:Name=""TxtUsbIndex"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,8""/>
                <TextBlock Text=""Min. Update-Intervall (ms):"" Tag=""i18n:t1_interval_lbl"" Style=""{StaticResource HintStyle}""/>
                <TextBox x:Name=""TxtMinInterval"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,8""/>
                <TextBlock Text=""WebSocket Event-Name:"" Tag=""i18n:t1_ws_lbl"" Style=""{StaticResource HintStyle}""/>
                <TextBox x:Name=""TxtWsEvent"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,10""/>
                <CheckBox x:Name=""ChkAutoStartOnLaunch"" Content=""Beim Start von Streamer.bot automatisch verbinden"" Tag=""i18n:t1_chk_autostart"" Style=""{StaticResource DarkCheckBox}"" Margin=""0,4,0,6""/>
                <CheckBox x:Name=""ChkAutoReconnect"" Content=""Auto-Reconnect bei Verbindungsverlust"" Tag=""i18n:t1_chk_autoreconn"" Style=""{StaticResource DarkCheckBox}"" Margin=""0,4,0,6""/>
                <CheckBox x:Name=""ChkWsBroadcast"" Content=""WebSocket-Broadcast aktivieren"" Tag=""i18n:t1_chk_ws"" Style=""{StaticResource DarkCheckBox}"" Margin=""0,4,0,12""/>
                <TextBlock Text=""ANT+ Network Key (Hex, lokal DPAPI-verschlüsselt):"" Tag=""i18n:t1_antkey_lbl"" Style=""{StaticResource HintStyle}""/>
                <StackPanel Orientation=""Horizontal"" Margin=""0,4,0,0"">
                  <PasswordBox x:Name=""PwdAntKey"" Width=""200"" PasswordChar=""*"" Style=""{StaticResource DarkPasswordBox}"" Margin=""0,0,6,0""/>
                  <TextBox x:Name=""TxtAntKeyPlain"" Width=""200"" Visibility=""Collapsed"" Style=""{StaticResource DarkTextBox}"" Margin=""0,0,6,0""/>
                  <Button x:Name=""BtnToggleAntKey"" Content=""👁"" Tag=""i18n:|tip:t1_antkey_tip"" ToolTip=""Key anzeigen / verbergen"" Style=""{StaticResource DarkButton}"" Padding=""10,6"" Margin=""0,0,6,0""/>
                  <Button x:Name=""BtnSaveAntKey"" Content=""🔒 Key speichern"" Tag=""i18n:t1_btn_savekey"" Style=""{StaticResource GreenButton}""/>
                </StackPanel>
              </StackPanel>
            </Border>
          </Grid>
        </ScrollViewer>
        <!-- Sub-Tab 1.1: Zonen & Alerts -->
        <ScrollViewer x:Name=""Tab1SubPanel1"" Grid.Row=""2"" Visibility=""Collapsed"" VerticalScrollBarVisibility=""Auto"">
          <Grid>
            <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""14""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
            <Border Grid.Column=""0"" Style=""{StaticResource CardStyle}"">
              <StackPanel>
                <TextBlock Text=""⚡ HERZFREQUENZZONEN &amp; COOLDOWNS"" Tag=""i18n:t1_zones_title"" Style=""{StaticResource CardTitleStyle}""/>
                <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,10""/>
                <TextBlock Text=""Normal ab (BPM):"" Tag=""i18n:t1_zone_normal"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtZoneNormal"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,6""/>
                <TextBlock Text=""Elevated ab (BPM):"" Tag=""i18n:t1_zone_elev"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtZoneElevated"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,6""/>
                <TextBlock Text=""High ab (BPM):"" Tag=""i18n:t1_zone_high"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtZoneHigh"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,6""/>
                <TextBlock Text=""Alert-Schwellenwert (BPM):"" Tag=""i18n:t1_alert_thresh"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtAlertThreshold"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,6""/>
                <TextBlock Text=""Zonen-Cooldown (Sekunden):"" Tag=""i18n:t1_zone_cd"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtZoneCooldown"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,6""/>
                <TextBlock Text=""Threshold-Cooldown (Sekunden):"" Tag=""i18n:t1_thresh_cd"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtThresholdCooldown"" Style=""{StaticResource DarkTextBox}""/>
              </StackPanel>
            </Border>
            <Border Grid.Column=""2"" Style=""{StaticResource CardStyle}"">
              <StackPanel>
                <TextBlock Text=""🔗 FOLGE-ACTIONS &amp; GLOBAL-VARIABLEN"" Tag=""i18n:t1_actions_title"" Style=""{StaticResource CardTitleStyle}""/>
                <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,10""/>
                <TextBlock Text=""Action OnHeartRateUpdated:"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtActionUpdated"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,6""/>
                <TextBlock Text=""Action OnHeartRateZoneChanged:"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtActionZone"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,6""/>
                <TextBlock Text=""Action OnHeartRateThresholdReached:"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtActionThreshold"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,8""/>
                <TextBlock Text=""GlobalVar BPM:"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtVarBpm"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,4""/>
                <TextBlock Text=""GlobalVar Connected:"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtVarConnected"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,4""/>
                <TextBlock Text=""GlobalVar Zone:"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtVarZone"" Style=""{StaticResource DarkTextBox}"" Margin=""0,3,0,4""/>
                <TextBlock Text=""GlobalVar LastUpdate:"" Style=""{StaticResource HintStyle}""/><TextBox x:Name=""TxtVarLastUpdate"" Style=""{StaticResource DarkTextBox}""/>
              </StackPanel>
            </Border>
          </Grid>
        </ScrollViewer>
        <!-- Sub-Tab 1.2: Live-Simulator -->
        <Border x:Name=""Tab1SubPanel2"" Grid.Row=""2"" Visibility=""Collapsed"" Style=""{StaticResource CardStyle}"">
          <StackPanel>
            <TextBlock Text=""🧪 LIVE-SIMULATOR &amp; MONITOR-STEUERUNG"" Tag=""i18n:t1_sim_title"" Style=""{StaticResource CardTitleStyle}""/>
            <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,12""/>
            <StackPanel Orientation=""Horizontal"" Margin=""0,0,0,16"">
              <Button x:Name=""BtnStartMonitor"" Content=""▶ ANT+ Monitor starten"" Tag=""i18n:t1_btn_startmon"" Style=""{StaticResource GreenButton}"" Margin=""0,0,8,0""/>
              <Button x:Name=""BtnStopMonitor"" Content=""■ ANT+ Monitor stoppen"" Tag=""i18n:t1_btn_stopmon"" Style=""{StaticResource DangerButton}""/>
            </StackPanel>
            <TextBlock x:Name=""TxtSimBpmVal"" Text=""98 BPM"" FontSize=""24"" FontWeight=""Bold"" Foreground=""#F5F5FF"" Margin=""0,0,0,6""/>
            <Slider x:Name=""SldSimBpm"" Style=""{StaticResource PurpleSlider}"" Value=""98"" Width=""380"" HorizontalAlignment=""Left"" Margin=""0,0,0,14""/>
            <Button x:Name=""BtnSimSend"" Content=""🚀 Test-BPM an Streamer.bot &amp; Overlay senden"" Tag=""i18n:t1_btn_simsend"" Style=""{StaticResource PrimaryButton}"" HorizontalAlignment=""Left""/>
          </StackPanel>
        </Border>
        <!-- Sub-Tab 1.3: Erweitert (Variablen — Standard-Layout) -->
        <Grid x:Name=""Tab1SubPanel3"" Grid.Row=""2"" Visibility=""Collapsed"">
          <Grid.RowDefinitions>
            <RowDefinition Height=""Auto""/>
            <RowDefinition Height=""12""/>
            <RowDefinition Height=""*""/>
          </Grid.RowDefinitions>
          <Border Grid.Row=""0"" Style=""{StaticResource CardStyle}"" Padding=""14,10"" Margin=""0"">
            <Grid>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width=""180""/>
                <ColumnDefinition Width=""10""/>
                <ColumnDefinition Width=""*""/>
                <ColumnDefinition Width=""10""/>
                <ColumnDefinition Width=""Auto""/>
              </Grid.ColumnDefinitions>
              <ComboBox x:Name=""CmbVarCat"" Grid.Column=""0"" Style=""{StaticResource DarkComboBox}"" MinHeight=""32""/>
              <TextBox x:Name=""TxtVarSearch"" Grid.Column=""2"" Style=""{StaticResource DarkTextBox}""/>
              <Button x:Name=""BtnVarReload"" Grid.Column=""4"" Content=""🔄 Live laden"" Tag=""i18n:var_btn_reload"" Style=""{StaticResource PrimaryButton}""/>
            </Grid>
          </Border>
          <Grid Grid.Row=""2"">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width=""*""/>
              <ColumnDefinition Width=""14""/>
              <ColumnDefinition Width=""380""/>
            </Grid.ColumnDefinitions>
            <Border Grid.Column=""0"" Style=""{StaticResource CardStyle}"" Margin=""0"">
              <DockPanel>
                <TextBlock DockPanel.Dock=""Top"" Text=""📋 STREAMER.BOT GLOBAL VARIABLES (LIVE)"" Tag=""i18n:var_list_title"" Style=""{StaticResource CardTitleStyle}"" Margin=""0,0,0,10""/>
                <ListBox x:Name=""ListPluginVars"" Background=""#17171E"" Foreground=""#F0F0F8"" BorderBrush=""#323242"" BorderThickness=""1""/>
              </DockPanel>
            </Border>
            <Border Grid.Column=""2"" Style=""{StaticResource CardStyle}"" Margin=""0"">
              <DockPanel>
                <Border DockPanel.Dock=""Bottom"" Background=""#1A1A24"" BorderBrush=""#323242"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12,10"" Margin=""0,12,0,0"">
                  <StackPanel>
                    <TextBlock Text=""➕ Freie Global-Variable setzen"" FontWeight=""SemiBold"" Foreground=""#E8E8F4"" FontSize=""12"" Margin=""0,0,0,8""/>
                    <TextBox x:Name=""TxtCustomVarKey"" Style=""{StaticResource DarkTextBox}"" Margin=""0,0,0,6""/>
                    <Grid>
                      <Grid.ColumnDefinitions>
                        <ColumnDefinition Width=""*""/>
                        <ColumnDefinition Width=""8""/>
                        <ColumnDefinition Width=""Auto""/>
                      </Grid.ColumnDefinitions>
                      <TextBox x:Name=""TxtCustomVarVal"" Grid.Column=""0"" Style=""{StaticResource DarkTextBox}""/>
                      <Button x:Name=""BtnCustomVarApply"" Grid.Column=""2"" Content=""Setzen"" Style=""{StaticResource PrimaryButton}"" Padding=""12,6""/>
                    </Grid>
                  </StackPanel>
                </Border>
                <StackPanel>
                  <TextBlock Text=""✏️ WERT KORRIGIEREN / LIVE SETZEN"" Style=""{StaticResource CardTitleStyle}"" Margin=""0,0,0,10""/>
                  <TextBlock x:Name=""TxtVarSelKey"" Text=""Variable auswählen"" FontWeight=""Bold"" Foreground=""#C49BFF"" FontFamily=""Consolas"" Margin=""0,0,0,8""/>
                  <TextBox x:Name=""TxtVarValue"" Style=""{StaticResource DarkTextBox}"" MinHeight=""56"" AcceptsReturn=""True"" TextWrapping=""Wrap"" Margin=""0,0,0,12""/>
                  <Grid>
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width=""*""/>
                      <ColumnDefinition Width=""8""/>
                      <ColumnDefinition Width=""Auto""/>
                      <ColumnDefinition Width=""8""/>
                      <ColumnDefinition Width=""Auto""/>
                    </Grid.ColumnDefinitions>
                    <Button x:Name=""BtnVarApply"" Grid.Column=""0"" Content=""✅ Live setzen"" Tag=""i18n:var_btn_apply"" Style=""{StaticResource GreenButton}""/>
                    <Button x:Name=""BtnVarReset"" Grid.Column=""2"" Content=""↺ Standard"" Style=""{StaticResource DarkButton}""/>
                    <Button x:Name=""BtnVarUnset"" Grid.Column=""4"" Content=""🗑"" ToolTip=""Variable löschen (Unset)"" Style=""{StaticResource DangerButton}"" Padding=""10,6""/>
                  </Grid>
                </StackPanel>
              </DockPanel>
            </Border>
          </Grid>
        </Grid>
      </Grid>

      <!-- TAB 2: SPRACHE & TEXTE (1:1 sbot_overlay_zelda Layout) -->
      <Grid x:Name=""TabPanel1"" Visibility=""Collapsed"">
        <Grid.RowDefinitions>
          <RowDefinition Height=""Auto""/>
          <RowDefinition Height=""12""/>
          <RowDefinition Height=""*""/>
        </Grid.RowDefinitions>
        <Border Grid.Row=""0"" Style=""{StaticResource CardStyle}"" Padding=""14,10"">
          <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
            <TextBlock Text=""🌐 Aktive Sprache:"" Tag=""i18n:lang_lbl"" VerticalAlignment=""Center"" FontWeight=""SemiBold"" Margin=""0,0,10,0""/>
            <ComboBox x:Name=""CmbLang"" Width=""170"" Style=""{StaticResource DarkComboBox}""/>
            <Button x:Name=""BtnLoadTemplate"" Content=""📋 Vorlage in Custom übernehmen"" Tag=""i18n:lang_btn_tpl"" Style=""{StaticResource DarkButton}"" Margin=""12,0,8,0""/>
            <Button x:Name=""BtnResetTexts"" Content=""↺ Texte zurücksetzen"" Tag=""i18n:lang_btn_reset"" Style=""{StaticResource DarkButton}""/>
          </StackPanel>
        </Border>
        <Grid Grid.Row=""2"">
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width=""300""/>
            <ColumnDefinition Width=""14""/>
            <ColumnDefinition Width=""*""/>
          </Grid.ColumnDefinitions>
          <Border Grid.Column=""0"" Style=""{StaticResource CardStyle}"" Padding=""10"">
            <DockPanel>
              <TextBlock DockPanel.Dock=""Top"" Text=""📝 NACHRICHTEN-SCHLÜSSEL (8)"" Tag=""i18n:lang_keys_title"" Style=""{StaticResource CardTitleStyle}""/>
              <ListBox x:Name=""ListMsgs"" Background=""#17171E"" Foreground=""#E8E8F4"" BorderBrush=""#323242"" BorderThickness=""1""/>
            </DockPanel>
          </Border>
          <Border Grid.Column=""2"" Style=""{StaticResource CardStyle}"">
            <DockPanel LastChildFill=""False"">
              <StackPanel DockPanel.Dock=""Top"">
                <TextBlock x:Name=""LblEditKey"" Text=""Text bearbeiten:"" Style=""{StaticResource CardTitleStyle}""/>
                <TextBox x:Name=""TxtMsgEditor"" Style=""{StaticResource DarkTextBox}"" AcceptsReturn=""True"" TextWrapping=""Wrap"" Height=""96"" VerticalContentAlignment=""Top"" Margin=""0,0,0,10""/>
                <TextBlock Text=""Platzhalter per Klick einfügen:"" Tag=""i18n:lang_placeholders_hint"" Style=""{StaticResource HintStyle}"" Margin=""0,0,0,6""/>
                <WrapPanel x:Name=""PnlTokens"" Margin=""0,0,0,12""/>
              </StackPanel>
              <Border DockPanel.Dock=""Bottom"" Background=""#17171E"" BorderBrush=""#3E3E54"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12,10"">
                <StackPanel>
                  <TextBlock Text=""💬 LIVE-CHAT-VORSCHAU"" Tag=""i18n:lang_preview_title"" Foreground=""#A970FF"" FontSize=""11"" FontWeight=""Bold"" Margin=""0,0,0,4""/>
                  <TextBlock x:Name=""TxtChatPreview"" Foreground=""#F0F0F8"" FontSize=""12.5"" TextWrapping=""Wrap""/>
                </StackPanel>
              </Border>
            </DockPanel>
          </Border>
        </Grid>
      </Grid>

      <!-- TAB 3: UPDATE & KANAL (1:1 sbot_overlay_zelda Layout) -->
      <Grid x:Name=""TabPanel2"" Visibility=""Collapsed"">
        <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""16""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
        <Border Grid.Column=""0"" Style=""{StaticResource CardStyle}"">
          <StackPanel>
            <TextBlock Text=""📡 UPDATE-KANAL &amp; AUTOMATIK"" Tag=""i18n:upd_chan_title"" Style=""{StaticResource CardTitleStyle}""/>
            <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,12""/>
            <Border x:Name=""BdChanStable"" Background=""#17171E"" BorderBrush=""#323242"" BorderThickness=""1.5"" CornerRadius=""6"" Padding=""12,10"" Margin=""0,0,0,10"">
              <StackPanel>
                <RadioButton x:Name=""RbChanStable"" GroupName=""UpdateChan"" Content=""📦 Stable (Offizielle GitHub-Releases)"" Tag=""i18n:upd_stable_radio"" Style=""{StaticResource DarkRadio}""/>
                <TextBlock Text=""Empfohlen für Produktiv-Streams — stabile Releases von main."" Tag=""i18n:upd_stable_hint"" Style=""{StaticResource HintStyle}"" Margin=""24,4,0,0""/>
              </StackPanel>
            </Border>
            <Border x:Name=""BdChanDev"" Background=""#17171E"" BorderBrush=""#9146FF"" BorderThickness=""1.5"" CornerRadius=""6"" Padding=""12,10"" Margin=""0,0,0,14"">
              <StackPanel>
                <RadioButton x:Name=""RbChanDev"" GroupName=""UpdateChan"" Content=""🧪 Dev / Beta (dev-Branch — Vorab-Tests)"" Tag=""i18n:upd_dev_radio"" Style=""{StaticResource DarkRadio}""/>
                <TextBlock Text=""Neueste Features &amp; Fixes direkt vom dev-Branch inkl. Rollback."" Tag=""i18n:upd_dev_hint"" Style=""{StaticResource HintStyle}"" Margin=""24,4,0,0""/>
              </StackPanel>
            </Border>
            <CheckBox x:Name=""ChkAutoUpdate"" Content=""Automatisch auf Updates prüfen (alle 24h)"" Tag=""i18n:upd_auto_chk"" Style=""{StaticResource DarkCheckBox}"" Margin=""0,0,0,10""/>
            <CheckBox x:Name=""ChkUpdateNotify"" Content=""Bei neuem Update im Twitch-Chat benachrichtigen"" Tag=""i18n:upd_notify_chk"" Style=""{StaticResource DarkCheckBox}"" Margin=""0,0,0,14""/>
            <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,12""/>
            <TextBlock Text=""🔑 GITHUB-TOKEN (OPTIONAL, DPAPI-VERSCHLÜSSELT)"" Tag=""i18n:upd_tok_title"" Style=""{StaticResource CardTitleStyle}""/>
            <TextBlock x:Name=""TxtTokenStatus"" Text=""Status: wird geprüft..."" Style=""{StaticResource HintStyle}"" Margin=""0,0,0,6""/>
            <PasswordBox x:Name=""PwdGitHubToken"" Style=""{StaticResource DarkPasswordBox}"" Margin=""0,0,0,8""/>
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""8""/><ColumnDefinition Width=""Auto""/></Grid.ColumnDefinitions>
              <Button x:Name=""BtnSaveToken"" Grid.Column=""0"" Content=""🔒 Token verschlüsselt speichern"" Tag=""i18n:upd_tok_save"" Style=""{StaticResource DarkButton}""/>
              <Button x:Name=""BtnClearToken"" Grid.Column=""2"" Content=""🗑️ Entfernen"" Tag=""i18n:upd_tok_clear"" Style=""{StaticResource DangerButton}""/>
            </Grid>
          </StackPanel>
        </Border>
        <Border Grid.Column=""2"" Style=""{StaticResource CardStyle}"">
          <DockPanel LastChildFill=""False"">
            <StackPanel DockPanel.Dock=""Top"">
              <TextBlock Text=""🚀 UPDATE-STEUERUNG"" Tag=""i18n:upd_ctrl_title"" Style=""{StaticResource CardTitleStyle}""/>
              <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,12""/>
              <Border x:Name=""BdUpdBanner"" Background=""#2E2414"" BorderBrush=""#F59E0B"" BorderThickness=""1.5"" CornerRadius=""6"" Padding=""12,10"" Margin=""0,0,0,12"">
                <StackPanel>
                  <TextBlock Text=""Installierte Version:"" Tag=""i18n:upd_installed_lbl"" Style=""{StaticResource HintStyle}""/>
                  <TextBlock x:Name=""TxtUpdBannerVer"" Text=""v1.0.0-dev (DEV)"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#FCD34D"" Margin=""0,2,0,2""/>
                  <TextBlock x:Name=""TxtUpdBannerRemote"" Text=""Remote-Version: wird geprüft..."" Foreground=""#FCD34D"" FontSize=""12"" Margin=""0,0,0,2""/>
                  <TextBlock x:Name=""TxtUpdBannerStatus"" Text=""Automatischer Abgleich mit GitHub läuft..."" Foreground=""#FDE68A"" FontSize=""12"" TextWrapping=""Wrap""/>
                </StackPanel>
              </Border>
              <Button x:Name=""BtnCheckNow"" Content=""🔍 Jetzt auf Updates prüfen"" Tag=""i18n:upd_btn_check"" Style=""{StaticResource DarkButton}"" Margin=""0,0,0,8""/>
              <Button x:Name=""BtnDlUpdate"" Content=""⬇️ Update herunterladen (update.sb)"" Tag=""i18n:upd_btn_dl"" Style=""{StaticResource PrimaryButton}"" Margin=""0,0,0,8""/>
              <Button x:Name=""BtnRollback"" Content=""⏪ Rollback auf letztes Stable-Release"" Tag=""i18n:upd_btn_rb"" Style=""{StaticResource AmberButton}"" Margin=""0,0,0,8""/>
              <Button x:Name=""BtnOpenUpdDir"" Content=""📂 Update-Ordner öffnen"" Tag=""i18n:upd_btn_open"" Style=""{StaticResource DarkButton}""/>
            </StackPanel>
            <TextBlock DockPanel.Dock=""Bottom"" Text=""plugins\sbot_heartrate\updates\&lt;ver|dev-sha&gt;\update.sb"" Style=""{StaticResource HintStyle}""/>
          </DockPanel>
        </Border>
      </Grid>

      <!-- TAB 4: SYSTEM & STATUS -->
      <Grid x:Name=""TabPanel3"" Visibility=""Collapsed"">
        <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""16""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
        <Border Grid.Column=""0"" Style=""{StaticResource CardStyle}"">
          <StackPanel>
            <DockPanel LastChildFill=""False"" Margin=""0,0,0,8"">
              <TextBlock DockPanel.Dock=""Left"" Text=""📡 LIVE-STATUS &amp; WARTUNG"" Tag=""i18n:sys_live_title"" Style=""{StaticResource CardTitleStyle}"" Margin=""0""/>
              <StackPanel DockPanel.Dock=""Right"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                <Ellipse Width=""8"" Height=""8"" Fill=""#22C55E"" Margin=""0,0,6,0""/>
                <TextBlock Text=""BEREIT"" Tag=""i18n:sys_badge_ready"" Foreground=""#4ADE80"" FontWeight=""Bold"" FontSize=""11.5""/>
              </StackPanel>
            </DockPanel>
            <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,12""/>
            <Border Background=""#17171E"" BorderBrush=""#3E3E54"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12,10"" Margin=""0,0,0,14"">
              <TextBlock x:Name=""TxtLiveStatus"" Text=""Monitor: STOPPED"" Foreground=""#E8E8F4"" FontSize=""12.5"" TextWrapping=""Wrap"" LineHeight=""20""/>
            </Border>
            <Button x:Name=""BtnReloadSettings"" Content=""🔄 settings.json von Disk neu laden"" Tag=""i18n:sys_btn_reload"" Style=""{StaticResource DarkButton}"" Margin=""0,0,0,8""/>
            <Button x:Name=""BtnOpenGitHub"" Content=""🌐 GitHub-Repository öffnen"" Tag=""i18n:sys_btn_github"" Style=""{StaticResource DarkButton}""/>
          </StackPanel>
        </Border>
        <Border Grid.Column=""2"" Style=""{StaticResource CardStyle}"">
          <DockPanel LastChildFill=""False"">
            <StackPanel DockPanel.Dock=""Top"">
              <TextBlock Text=""🛠️ DIAGNOSE, DEBUG &amp; ABLAGE"" Tag=""i18n:sys_diag_title"" Style=""{StaticResource CardTitleStyle}""/>
              <Border Height=""1"" Background=""#30303E"" Margin=""0,0,0,12""/>
              <CheckBox x:Name=""ChkDebug"" Content=""Erweitertes Debug-Logging im Streamer.bot-Log aktivieren"" Tag=""i18n:sys_debug_chk"" Style=""{StaticResource DarkCheckBox}"" Margin=""0,0,0,14""/>
              <Border Background=""#17171E"" BorderBrush=""#3E3E54"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12,10"" Margin=""0,0,0,14"">
                <TextBlock Text=""💾 plugins\sbot_heartrate\&#10;• data\settings.json&#10;• data\backups\ (last 10)&#10;• data\ant_network_key.txt&#10;• lib\ (ANT+ SDK DLLs)&#10;• updates\&lt;ver|dev-sha&gt;\"" Style=""{StaticResource HintStyle}"" LineHeight=""18""/>
              </Border>
            </StackPanel>
            <StackPanel DockPanel.Dock=""Bottom"">
              <Grid Margin=""0,0,0,8"">
                <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""10""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
                <Button x:Name=""BtnOpenPluginDir"" Grid.Column=""0"" Content=""📂 Plugin-Ordner"" Tag=""i18n:sys_btn_plugin_dir"" Style=""{StaticResource DarkButton}""/>
                <Button x:Name=""BtnOpenDataDir"" Grid.Column=""2"" Content=""📁 Data-Ordner"" Tag=""i18n:sys_btn_data_dir"" Style=""{StaticResource DarkButton}""/>
              </Grid>
              <Grid>
                <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""10""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
                <Button x:Name=""BtnOpenBackupsDir"" Grid.Column=""0"" Content=""🗂️ Backups-Ordner"" Tag=""i18n:sys_btn_backups_dir"" Style=""{StaticResource DarkButton}""/>
                <Button x:Name=""BtnMigrate"" Grid.Column=""2"" Content=""📋 Legacy-Migration"" Tag=""i18n:sys_btn_migrate"" Style=""{StaticResource AmberButton}""/>
              </Grid>
            </StackPanel>
          </DockPanel>
        </Border>
      </Grid>

      <!-- TAB 5: CHANGELOG (1:1 sbot_overlay_zelda Layout) -->
      <Grid x:Name=""TabPanel4"" Visibility=""Collapsed"">
        <Border Style=""{StaticResource CardStyle}"">
          <DockPanel LastChildFill=""True"">
            <DockPanel DockPanel.Dock=""Top"" Margin=""0,0,0,8"">
              <TextBlock Text=""📜 LETZTE FIXES &amp; ÄNDERUNGEN (GITHUB)"" Tag=""i18n:chg_title"" Foreground=""#D7C2FF"" FontWeight=""Bold"" FontSize=""12.5"" VerticalAlignment=""Center""/>
              <StackPanel DockPanel.Dock=""Right"" Orientation=""Horizontal"" HorizontalAlignment=""Right"">
                <Button x:Name=""BtnLogDev"" Content=""🧪 Dev-Commits"" Tag=""i18n:chg_btn_dev"" Style=""{StaticResource DarkButton}"" Padding=""10,5"" Margin=""0,0,6,0""/>
                <Button x:Name=""BtnLogStable"" Content=""📦 Releases"" Tag=""i18n:chg_btn_stable"" Style=""{StaticResource DarkButton}"" Padding=""10,5"" Margin=""0,0,10,0""/>
                <Button x:Name=""BtnReloadChangelog"" Content=""🔄 Aktualisieren"" Tag=""i18n:chg_btn_refresh"" Style=""{StaticResource DarkButton}"" Padding=""10,5"" Margin=""0,0,6,0""/>
                <Button x:Name=""BtnLogOpenGitHub"" Content=""🌐 Auf GitHub öffnen"" Tag=""i18n:chg_btn_github"" Style=""{StaticResource DarkButton}"" Padding=""10,5""/>
              </StackPanel>
            </DockPanel>
            <Border DockPanel.Dock=""Top"" Height=""1"" Background=""#30303E"" Margin=""0,0,0,10""/>
            <TextBlock x:Name=""TxtChangelogMeta"" DockPanel.Dock=""Top"" Text=""Lade Changelog..."" Style=""{StaticResource HintStyle}"" Margin=""0,0,0,10""/>
            <ScrollViewer VerticalScrollBarVisibility=""Auto"" HorizontalScrollBarVisibility=""Disabled"">
              <StackPanel x:Name=""PnlChangelogList"" Margin=""0,0,4,0""/>
            </ScrollViewer>
          </DockPanel>
        </Border>
      </Grid>
    </Grid>
  </DockPanel>
</Window>";
    }

    // =========================================================================
    // 9. SECURITY, HTTP, VALIDATION & HELPER UTILITIES
    // =========================================================================
    private static string SanitizeSlug(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "sensor";
        string cleaned = SlugCleanupRegex.Replace(input.Trim().ToLowerInvariant(), "_").Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "sensor" : cleaned;
    }

    public static string MakeUniqueSlug(string name, List<SensorProfile> existing, SensorProfile exclude = null)
    {
        string baseSlug = SanitizeSlug(name);
        if (existing == null || existing.Count == 0) return baseSlug;
        string candidate = baseSlug;
        int suffix = 2;
        while (true)
        {
            bool conflict = false;
            for (int i = 0; i < existing.Count; i++)
            {
                if (existing[i] == null || object.ReferenceEquals(existing[i], exclude)) continue;
                if (string.Equals(existing[i].Slug, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    conflict = true;
                    break;
                }
            }
            if (!conflict) return candidate;
            candidate = baseSlug + "_" + suffix++;
        }
    }

    private string HttpGetBounded(string url, string expectedHost, string acceptHeader, int timeoutMs, int maxBytes)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri currentUri) ||
                !string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(currentUri.Host, expectedHost, StringComparison.OrdinalIgnoreCase))
                return null;

            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

            for (int hop = 0; hop <= 3; hop++)
            {
                var req = (HttpWebRequest)WebRequest.Create(currentUri);
                req.Method = "GET";
                req.AllowAutoRedirect = false;
                if (!string.IsNullOrEmpty(acceptHeader)) req.Accept = acceptHeader;
                req.UserAgent = "Streamer.bot-" + GitHubRepoName + "/" + ScriptVersion;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                if (hop == 0)
                {
                    string token = GetOptionalGitHubToken();
                    if (!string.IsNullOrEmpty(token)) req.Headers["Authorization"] = "Bearer " + token;
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                    {
                        string loc = resp.Headers["Location"];
                        if (string.IsNullOrEmpty(loc) || !Uri.TryCreate(currentUri, loc, out Uri nextUri) ||
                            !string.Equals(nextUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                            return null;
                        currentUri = nextUri;
                        continue;
                    }
                    using (Stream stream = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int total = 0, read;
                        while (stream != null && (read = stream.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += read;
                            if (total > maxBytes) return null;
                            ms.Write(buf, 0, read);
                        }
                        return Encoding.UTF8.GetString(ms.ToArray());
                    }
                }
            }
            return null;
        }
        catch { return null; }
    }

    private bool ValidateStreamerBotImportPayload(string payload, out string error)
    {
        error = null;
        try
        {
            byte[] raw = Convert.FromBase64String(payload);
            if (raw.Length < 10 || raw[0] != 'S' || raw[1] != 'B' || raw[2] != 'A' || raw[3] != 'E')
            {
                error = "Ungültiger SBAE-Header.";
                return false;
            }
            using (var ms = new MemoryStream(raw, 4, raw.Length - 4))
            using (var gz = new GZipStream(ms, CompressionMode.Decompress))
            using (var outMs = new MemoryStream())
            {
                byte[] buf = new byte[8192];
                int total = 0, read;
                while ((read = gz.Read(buf, 0, buf.Length)) > 0)
                {
                    total += read;
                    if (total > MaxImportDecompressedBytes) { error = "Payload zu groß."; return false; }
                    outMs.Write(buf, 0, read);
                }
                JObject.Parse(Encoding.UTF8.GetString(outMs.ToArray()));
            }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private bool VerifyPayloadSha256(string payloadText, string expectedFileName, string sha256SumsContent, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(sha256SumsContent)) { error = "SHA256SUMS fehlt."; return false; }
        string expectedHash = null;
        string[] lines = sha256SumsContent.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            int sep = line.IndexOfAny(new char[] { ' ', '\t' });
            if (sep <= 0) continue;
            string hashPart = line.Substring(0, sep).Trim().ToLowerInvariant();
            string namePart = line.Substring(sep).Trim().TrimStart('*');
            if (string.Equals(Path.GetFileName(namePart), expectedFileName, StringComparison.OrdinalIgnoreCase) && hashPart.Length == 64)
            {
                expectedHash = hashPart;
                break;
            }
        }
        if (string.IsNullOrEmpty(expectedHash)) { error = "Kein Hash-Eintrag gefunden."; return false; }
        using (var sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(new UTF8Encoding(false).GetBytes(payloadText ?? ""));
            var sb = new StringBuilder(64);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            if (!string.Equals(sb.ToString(), expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                error = "SHA-256 Hash stimmt nicht überein.";
                return false;
            }
        }
        return true;
    }

    private void EnsurePluginDirectoryAndReadmeLink()
    {
        try
        {
            string root = Path.GetFullPath(GetPluginRootDirectory());
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, PluginLibFolderName));
            string urlPath = Path.Combine(root, PluginReadmeUrlFallbackFileName);
            if (!File.Exists(Path.Combine(root, PluginReadmeLinkFileName)) && !File.Exists(urlPath))
                File.WriteAllText(urlPath, "[InternetShortcut]\r\nURL=" + GitHubRepoUrl + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    private string GetOptionalGitHubToken()
    {
        string t = ReadSecretFile(GitHubTokenFileName);
        if (!string.IsNullOrEmpty(t)) return t;
        try
        {
            string env = Environment.GetEnvironmentVariable(GitHubTokenEnvVar);
            if (!string.IsNullOrWhiteSpace(env)) return StripControlChars(env).Trim();
        }
        catch { }
        return "";
    }

    private static void OpenFolderInExplorer(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch { }
    }

    private bool TryCopyToClipboard(string text)
    {
        try
        {
            string clipPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "clip.exe");
            if (!File.Exists(clipPath)) return false;
            var psi = new ProcessStartInfo { FileName = clipPath, UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                if (p == null) return false;
                using (var sw = p.StandardInput) { sw.Write(text); }
                return p.WaitForExit(3000) && p.ExitCode == 0;
            }
        }
        catch { return false; }
    }

    private bool HasBroadcasterPermission(out string userName)
    {
        userName = GetArgString("user");
        if (string.IsNullOrEmpty(userName)) userName = GetArgString("userName");
        if (IsArgTrue("isFromSharedChatGuest")) return false;
        string userId = GetArgString("userId");
        string bcId = GetArgString("broadcastUserId");
        if (!string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(bcId))
            return string.Equals(userId, bcId, StringComparison.OrdinalIgnoreCase);
        return string.IsNullOrEmpty(userId) && string.IsNullOrEmpty(userName) && string.IsNullOrEmpty(GetArgString("commandSource"));
    }

    private bool IsManualUpdateRateLimited()
    {
        string raw = GetGlobalStringRaw(VarLastManualUpdateIso);
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out DateTime last))
            return (GetUtcNow() - last).TotalSeconds < ManualUpdateCooldownSeconds;
        return false;
    }

    private static string NormalizeVersionString(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "";
        string s = tag.Trim().TrimStart('v', 'V');
        int dash = s.IndexOf('-');
        return dash > 0 ? s.Substring(0, dash) : s;
    }

    private static bool IsNewerVersion(string current, string latest)
    {
        if (Version.TryParse(NormalizeVersionString(current), out Version vCur) &&
            Version.TryParse(NormalizeVersionString(latest), out Version vLat))
            return vLat > vCur;
        return false;
    }

    private static string ValidateReleaseUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri u) &&
            u.AbsoluteUri.StartsWith(GitHubReleaseUrlPrefix, StringComparison.OrdinalIgnoreCase))
            return u.AbsoluteUri;
        return GitHubReleasesFallbackUrl;
    }

    private string FormatChatSafePath(string fullPath, bool isDir)
    {
        string name = Path.GetFileName(fullPath ?? "");
        return string.IsNullOrEmpty(name) ? @".\update.sb" : @".\" + name;
    }

    private void SafeSendMessage(string msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return;
        string cleaned = StripControlChars(msg);
        if (cleaned.Length > MaxChatMessageLength) cleaned = cleaned.Substring(0, MaxChatMessageLength);
        try { CPH.SendMessage(cleaned, true); } catch { }
    }

    private static string SanitizeLogText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string c = StripControlChars(text);
        return c.Length > 300 ? c.Substring(0, 300) + "..." : c;
    }

    private static string SanitizeUserName(string u)
    {
        string c = StripControlChars(u ?? "").Trim();
        return string.IsNullOrEmpty(c) ? "User" : c;
    }

    private static string StripControlChars(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
            if (!char.IsControl(s[i])) sb.Append(s[i]);
        return sb.ToString();
    }

    private string GetArgString(string key)
    {
        if (CPH.TryGetArg(key, out object val) && val != null)
            return val.ToString().Trim();
        return "";
    }

    private int GetArgInt(string key, int fallback)
    {
        if (CPH.TryGetArg(key, out object val) && val != null && int.TryParse(val.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
            return n;
        return fallback;
    }

    private bool GetArgBool(string key, bool fallback)
    {
        string s = GetArgString(key);
        return string.IsNullOrEmpty(s) ? fallback : ParseBoolLoose(s, fallback);
    }

    private bool IsArgTrue(string key) { return ParseBoolLoose(GetArgString(key), false); }

    private static bool ParseBoolLoose(string s, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(s)) return fallback;
        string l = s.Trim().ToLowerInvariant();
        if (l == "true" || l == "1" || l == "yes" || l == "on") return true;
        if (l == "false" || l == "0" || l == "no" || l == "off") return false;
        return fallback;
    }

    private string GetGlobalStringRaw(string key)
    {
        try
        {
            string s = CPH.GetGlobalVar<string>(key, true);
            if (!string.IsNullOrEmpty(s)) return s;
        }
        catch { }
        try
        {
            object val = CPH.GetGlobalVar<object>(key, true);
            return val != null ? val.ToString() : "";
        }
        catch { return ""; }
    }

    private void SetVar(string key, string value)
    {
        try { CPH.SetGlobalVar(key, value ?? "", true); } catch { }
    }

    // -------------------------------------------------------------------------
    // Responsives Masonry-Kachel-Panel (3 -> 2 -> 1 Spalte, 100% Height)
    // -------------------------------------------------------------------------
    private sealed class MasonryPanel : Panel
    {
        public double MinColumnWidth { get; set; }
        public int MaxColumns { get; set; }
        public double Spacing { get; set; }

        public MasonryPanel()
        {
            MinColumnWidth = 340.0;
            MaxColumns = 3;
            Spacing = 14.0;
        }

        private int GetColumnCount(double availableWidth, int visibleCount)
        {
            int maxAllowed = MaxColumns < 1 ? 1 : MaxColumns;
            if (visibleCount > 0 && visibleCount < maxAllowed)
                maxAllowed = visibleCount;
            if (double.IsInfinity(availableWidth) || double.IsNaN(availableWidth) || availableWidth <= 0)
                return maxAllowed;
            double step = (MinColumnWidth > 1.0 ? MinColumnWidth : 340.0) + Spacing;
            int cols = (int)Math.Floor((availableWidth + Spacing) / step);
            if (cols < 1) cols = 1;
            if (cols > maxAllowed) cols = maxAllowed;
            return cols;
        }

        private static int FindShortestColumn(double[] heights)
        {
            int best = 0;
            double bestVal = heights[0];
            for (int i = 1; i < heights.Length; i++)
            {
                if (heights[i] < bestVal) { bestVal = heights[i]; best = i; }
            }
            return best;
        }

        private static double FindMaxHeight(double[] heights)
        {
            double maxVal = 0.0;
            for (int i = 0; i < heights.Length; i++)
                if (heights[i] > maxVal) maxVal = heights[i];
            return maxVal;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            int visibleCount = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
                if (InternalChildren[i].Visibility != Visibility.Collapsed) visibleCount++;

            int cols = GetColumnCount(availableSize.Width, visibleCount);
            bool infW = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width);
            double colWidth = infW ? MinColumnWidth : Math.Floor((availableSize.Width - Spacing * (cols - 1)) / cols);
            if (colWidth < 120.0) colWidth = 120.0;

            double[] colHeights = new double[cols];
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                UIElement child = InternalChildren[i];
                if (child.Visibility == Visibility.Collapsed) continue;
                child.Measure(new Size(colWidth, double.PositiveInfinity));
                int shortest = FindShortestColumn(colHeights);
                if (colHeights[shortest] > 0.0) colHeights[shortest] += Spacing;
                colHeights[shortest] += child.DesiredSize.Height;
            }

            double totalW = infW ? cols * colWidth + Spacing * (cols - 1) : availableSize.Width;
            return new Size(totalW, FindMaxHeight(colHeights));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            int visibleCount = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
                if (InternalChildren[i].Visibility != Visibility.Collapsed) visibleCount++;

            int cols = GetColumnCount(finalSize.Width, visibleCount);
            double colWidth = Math.Floor((finalSize.Width - Spacing * (cols - 1)) / cols);
            if (colWidth < 120.0) colWidth = 120.0;

            var colItems = new List<UIElement>[cols];
            for (int c = 0; c < cols; c++) colItems[c] = new List<UIElement>();

            double[] colHeights = new double[cols];
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                UIElement child = InternalChildren[i];
                if (child.Visibility == Visibility.Collapsed) continue;
                int shortest = FindShortestColumn(colHeights);
                if (colHeights[shortest] > 0.0) colHeights[shortest] += Spacing;
                colHeights[shortest] += child.DesiredSize.Height;
                colItems[shortest].Add(child);
            }

            double maxColHeight = FindMaxHeight(colHeights);
            double targetHeight = maxColHeight;
            if (!double.IsInfinity(finalSize.Height) && !double.IsNaN(finalSize.Height) && finalSize.Height > targetHeight)
                targetHeight = finalSize.Height;

            for (int c = 0; c < cols; c++)
            {
                List<UIElement> list = colItems[c];
                if (list.Count == 0) continue;
                double x = c * (colWidth + Spacing);
                double y = 0.0;
                double extra = targetHeight - colHeights[c];
                if (extra < 0.0) extra = 0.0;

                for (int k = 0; k < list.Count; k++)
                {
                    UIElement child = list[k];
                    double h = child.DesiredSize.Height;
                    if (k == list.Count - 1) h += extra;
                    child.Arrange(new Rect(x, y, colWidth, h));
                    y += h + Spacing;
                }
            }

            return new Size(finalSize.Width, targetHeight);
        }
    }

    private static MasonryPanel ConvertContainerToMasonry(FrameworkElement container, double minColumnWidth = 340.0, int maxColumns = 3, double spacing = 14.0)
    {
        if (container == null) return null;
        Panel sourcePanel = container as Panel;
        ScrollViewer targetSv = container as ScrollViewer;
        if (targetSv != null)
            sourcePanel = targetSv.Content as Panel;
        if (sourcePanel == null) return null;

        var rawItems = new List<UIElement>();
        for (int i = 0; i < sourcePanel.Children.Count; i++)
            rawItems.Add(sourcePanel.Children[i]);
        sourcePanel.Children.Clear();

        var cards = new List<UIElement>();
        for (int i = 0; i < rawItems.Count; i++)
        {
            StackPanel sp = rawItems[i] as StackPanel;
            if (sp != null && sp.Children.Count > 0)
            {
                bool allBorders = true;
                for (int j = 0; j < sp.Children.Count; j++)
                    if (!(sp.Children[j] is Border)) { allBorders = false; break; }
                if (allBorders)
                {
                    var sub = new List<UIElement>();
                    for (int j = 0; j < sp.Children.Count; j++) sub.Add(sp.Children[j]);
                    sp.Children.Clear();
                    cards.AddRange(sub);
                    continue;
                }
            }
            cards.Add(rawItems[i]);
        }

        var masonry = new MasonryPanel
        {
            MinColumnWidth = minColumnWidth,
            MaxColumns = maxColumns,
            Spacing = spacing,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 0, 4, 8)
        };

        for (int i = 0; i < cards.Count; i++)
        {
            FrameworkElement fe = cards[i] as FrameworkElement;
            if (fe != null)
            {
                fe.Width = double.NaN;
                fe.VerticalAlignment = VerticalAlignment.Stretch;
                fe.Margin = new Thickness(0);
            }
            masonry.Children.Add(cards[i]);
        }

        if (targetSv != null)
        {
            targetSv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            targetSv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            targetSv.Content = masonry;
            return masonry;
        }

        Grid hostGrid = container as Grid;
        if (hostGrid != null)
        {
            hostGrid.ColumnDefinitions.Clear();
            hostGrid.RowDefinitions.Clear();
            var sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = masonry
            };
            hostGrid.Children.Add(sv);
        }
        return masonry;
    }
}
