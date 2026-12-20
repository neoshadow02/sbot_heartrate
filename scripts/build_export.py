#!/usr/bin/env python3
"""
Dual-Package Exporter for sbot_heartrate (Streamer.bot v1.0.7+, schema version 24).
Generates import.sb, update.sb, SHA256SUMS, and syncs README.md inline import block.
"""
import base64
import gzip
import hashlib
import json
import pathlib
import re

REPO = pathlib.Path(__file__).resolve().parent.parent
MAIN_CS = REPO / "main.cs"
IMPORT_SB = REPO / "import.sb"
UPDATE_SB = REPO / "update.sb"
SHA256SUMS = REPO / "SHA256SUMS"
README_MD = REPO / "README.md"
CATALOG_JSON = REPO / "plugin.catalog.json"

DEFAULT_QUEUE = "00000000-0000-0000-0000-000000000000"

PORTABLE_REFS = [
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\mscorlib.dll",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.dll",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Core.dll",
    r".\Newtonsoft.Json.dll",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationFramework.dll",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll",
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Xaml.dll",
]

# Stable deterministic GUIDs for sbot_heartrate
GUIDS = {
    "core_action": "a1b2c3d4-7101-4a01-9001-100000000001",
    "core_cs_sub": "a1b2c3d4-7101-4a01-9001-100000000002",
    "gui_action": "a1b2c3d4-7101-4a01-9001-100000000010",
    "gui_trig": "a1b2c3d4-7101-4a01-9001-100000000011",
    "gui_sub": "a1b2c3d4-7101-4a01-9001-100000000012",
    "start_action": "a1b2c3d4-7101-4a01-9001-100000000020",
    "start_sub": "a1b2c3d4-7101-4a01-9001-100000000021",
    "stop_action": "a1b2c3d4-7101-4a01-9001-100000000030",
    "stop_sub": "a1b2c3d4-7101-4a01-9001-100000000031",
    "test_action": "a1b2c3d4-7101-4a01-9001-100000000040",
    "test_sub": "a1b2c3d4-7101-4a01-9001-100000000041",
    "upd_check_action": "a1b2c3d4-7101-4a01-9001-100000000050",
    "upd_check_sub": "a1b2c3d4-7101-4a01-9001-100000000051",
    "upd_dl_action": "a1b2c3d4-7101-4a01-9001-100000000060",
    "upd_dl_sub": "a1b2c3d4-7101-4a01-9001-100000000061",
    "ex_updated_action": "a1b2c3d4-7101-4a01-9001-100000000070",
    "ex_updated_comment": "a1b2c3d4-7101-4a01-9001-100000000071",
    "ex_zone_action": "a1b2c3d4-7101-4a01-9001-100000000080",
    "ex_zone_comment": "a1b2c3d4-7101-4a01-9001-100000000081",
    "ex_thr_action": "a1b2c3d4-7101-4a01-9001-100000000090",
    "ex_thr_comment": "a1b2c3d4-7101-4a01-9001-100000000091",
}


def encode_sb(obj: dict) -> str:
    json_bytes = json.dumps(obj, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    payload = b"SBAE" + gzip.compress(json_bytes, compresslevel=9, mtime=0)
    sb = base64.b64encode(payload).decode("ascii")
    assert sb.startswith("U0JBRR+LCAAAAAAA")
    return sb


def make_exec_method(sub_id: str, method: str, index: int = 0) -> dict:
    return {
        "executeCodeId": GUIDS["core_cs_sub"],
        "method": method,
        "runOnUiThread": False,
        "saveResultToVariable": False,
        "saveToVariable": None,
        "id": sub_id,
        "weight": 0.0,
        "type": 99998,
        "parentId": None,
        "enabled": True,
        "index": index,
    }


def make_comment(sub_id: str, text: str, color: str = "#38BDF8", index: int = 0) -> dict:
    return {
        "value": text,
        "color": color,
        "id": sub_id,
        "weight": 0.0,
        "type": 1009,
        "parentId": None,
        "enabled": True,
        "index": index,
    }


def make_action(aid: str, name: str, group: str, sub_actions: list, triggers: list = None) -> dict:
    return {
        "id": aid,
        "queue": DEFAULT_QUEUE,
        "enabled": True,
        "excludeFromHistory": False,
        "excludeFromPending": False,
        "name": name,
        "group": group,
        "alwaysRun": False,
        "randomAction": False,
        "concurrent": False,
        "triggers": triggers or [],
        "subActions": sub_actions,
        "collapsedGroups": [],
    }


def main():
    cs_bytes = MAIN_CS.read_bytes()
    cs_text = cs_bytes.decode("utf-8")
    m = re.search(r'private\s+const\s+string\s+ScriptVersion\s*=\s*"([^"]+)"\s*;', cs_text)
    version = m.group(1) if m else "1.0.0-dev"
    b64_code = base64.b64encode(cs_bytes).decode("ascii")

    core_action = make_action(
        GUIDS["core_action"],
        "[Heart Rate] - Core - Main Engine",
        "[sbot_heartrate] Heart Rate - Core",
        [
            {
                "name": "sbot_heartrate Core",
                "code": "",
                "byteCode": b64_code,
                "references": PORTABLE_REFS,
                "saveResult": False,
                "precompile": True,
                "delayedStart": False,
                "id": GUIDS["core_cs_sub"],
                "weight": 0.0,
                "type": 99999,
                "parentId": None,
                "enabled": True,
                "index": 0,
            }
        ],
    )

    gui_action = make_action(
        GUIDS["gui_action"],
        "[Heart Rate] - Settings GUI - Open GUI",
        "[sbot_heartrate] Heart Rate - Settings GUI",
        [make_exec_method(GUIDS["gui_sub"], "OpenSettingsGui")],
        triggers=[
            {
                "variables": {},
                "id": GUIDS["gui_trig"],
                "type": 702,
                "enabled": True,
                "exclusions": [],
            }
        ],
    )

    start_action = make_action(
        GUIDS["start_action"],
        "[Heart Rate] - Core - Start Monitor",
        "[sbot_heartrate] Heart Rate - Core",
        [
            make_comment("b9c0d1e2-1111-4000-8000-000000000001", "Optionaler Trigger: Core -> System -> Streamer.bot Started oder Twitch -> Stream -> Online"),
            make_exec_method(GUIDS["start_sub"], "StartMonitor", index=1),
        ],
    )

    stop_action = make_action(
        GUIDS["stop_action"],
        "[Heart Rate] - Core - Stop Monitor",
        "[sbot_heartrate] Heart Rate - Core",
        [make_exec_method(GUIDS["stop_sub"], "StopMonitor")],
    )

    test_action = make_action(
        GUIDS["test_action"],
        "[Heart Rate] - Core - Send Test BPM",
        "[sbot_heartrate] Heart Rate - Core",
        [
            make_comment("b9c0d1e2-1111-4000-8000-000000000002", "Sendet Test-BPM sofort (ohne Throttle). Optionale Args: bpm (98), sensorSlug (primary), sensorName (Haupt-Sensor), connected (true), isPrimary (true)"),
            make_exec_method(GUIDS["test_sub"], "SendTestBpm", index=1),
        ],
        triggers=[
            {
                "variables": {},
                "id": "b9c0d1e2-1111-4000-8000-000000000005",
                "type": 702,
                "enabled": True,
                "exclusions": [],
            }
        ],
    )

    upd_check_action = make_action(
        GUIDS["upd_check_action"],
        "[Heart Rate] - Core - Update Check (!hrUpdate)",
        "[sbot_heartrate] Heart Rate - Core",
        [
            make_comment("b9c0d1e2-1111-4000-8000-000000000003", "Pflicht-Trigger: Core -> Commands -> Command Triggered (!hrUpdate, nur Broadcaster)"),
            make_exec_method(GUIDS["upd_check_sub"], "CheckUpdateManual", index=1),
        ],
    )

    upd_dl_action = make_action(
        GUIDS["upd_dl_action"],
        "[Heart Rate] - Core - Update Download (!hrGetUpdate)",
        "[sbot_heartrate] Heart Rate - Core",
        [
            make_comment("b9c0d1e2-1111-4000-8000-000000000004", "Pflicht-Trigger: Core -> Commands -> Command Triggered (!hrGetUpdate, nur Broadcaster)"),
            make_exec_method(GUIDS["upd_dl_sub"], "DownloadUpdate", index=1),
        ],
    )

    ex_updated = make_action(
        GUIDS["ex_updated_action"],
        "[Heart Rate] - OnHeartRateUpdated",
        "[sbot_heartrate] Heart Rate - Examples",
        [make_comment(GUIDS["ex_updated_comment"], "Wird automatisch getriggert bei neuem BPM-Wert. Args: %bpm%, %zone%, %connected%, %delta%, %sensorName%, %sensorSlug%, %isPrimary%")],
    )

    ex_zone = make_action(
        GUIDS["ex_zone_action"],
        "[Heart Rate] - OnHeartRateZoneChanged",
        "[sbot_heartrate] Heart Rate - Examples",
        [make_comment(GUIDS["ex_zone_comment"], "Wird mit Cooldown getriggert bei Zonenwechsel. Args: %previousZone% -> %zone%, %bpm%, %sensorName%")],
    )

    ex_thr = make_action(
        GUIDS["ex_thr_action"],
        "[Heart Rate] - OnHeartRateThresholdReached",
        "[sbot_heartrate] Heart Rate - Examples",
        [make_comment(GUIDS["ex_thr_comment"], "Wird mit Cooldown getriggert ab Alert-Schwellenwert. Args: %bpm%, %threshold%, %zone%, %sensorName%")],
    )

    def wrap_root(actions_list):
        return {
            "meta": {
                "name": "sbot_heartrate",
                "author": "NEoShadow02",
                "version": version,
                "description": "ANT+ Multi-Sensor Heart Rate Monitor Plugin for Streamer.bot",
                "autoRunAction": None,
                "minimumVersion": None,
            },
            "data": {
                "actions": actions_list,
                "queues": [],
                "commands": [],
                "websocketServers": [],
                "websocketClients": [],
                "timers": [],
            },
            "version": 24,
            "exportedFrom": "1.0.7",
            "minimumVersion": "1.0.0-alpha.1",
        }

    import_str = encode_sb(wrap_root([
        core_action, gui_action, start_action, stop_action, test_action,
        upd_check_action, upd_dl_action, ex_updated, ex_zone, ex_thr,
    ]))
    update_str = encode_sb(wrap_root([core_action]))

    import_bytes = (import_str + "\n").encode("ascii")
    update_bytes = (update_str + "\n").encode("ascii")
    IMPORT_SB.write_bytes(import_bytes)
    UPDATE_SB.write_bytes(update_bytes)

    h_imp = hashlib.sha256(import_bytes).hexdigest()
    h_upd = hashlib.sha256(update_bytes).hexdigest()
    SHA256SUMS.write_bytes(f"{h_imp}  import.sb\n{h_upd}  update.sb\n".encode("utf-8"))

    if README_MD.exists():
        readme = README_MD.read_text(encoding="utf-8")
        marker_pat = re.compile(r"(<!-- IMPORT_SB_START -->).*?(<!-- IMPORT_SB_END -->)", re.DOTALL)
        replacement = f"<!-- IMPORT_SB_START -->\n<details>\n<summary>📦 Streamer.bot Import-String (import.sb) aufklappen</summary>\n\n```text\n{import_str}\n```\n\n</details>\n<!-- IMPORT_SB_END -->"
        if marker_pat.search(readme):
            README_MD.write_text(marker_pat.sub(replacement, readme), encoding="utf-8")

    if CATALOG_JSON.exists():
        catalog = json.loads(CATALOG_JSON.read_text(encoding="utf-8"))
        if catalog.get("version") != version:
            catalog["version"] = version
            CATALOG_JSON.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    print(f"[OK] Exported import.sb ({len(import_str)} chars), update.sb ({len(update_str)} chars), SHA256SUMS (v{version})")


if __name__ == "__main__":
    main()
