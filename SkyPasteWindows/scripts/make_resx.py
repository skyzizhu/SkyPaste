#!/usr/bin/env python3
"""Convert macOS .strings localization files into .NET .resx files.

Reads skypaste/Resources/<lang>.lproj/Localizable.strings from the sibling
macOS project, applies platform adaptations (Finder -> Explorer, Cmd -> Ctrl,
Windows key labels, ...), and writes Strings.resx (+ language variants)
into src/SkyPaste.Core/Localization/.
"""
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
STRINGS_DIR = os.path.join(ROOT, "skypaste", "Resources")
OUT_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "src", "SkyPaste.Core", "Localization"))

LANGS = ["en", "zh-Hans", "zh-Hant", "ja", "ko", "fr"]

# key renames: old -> new
RENAMES = {
    "menu.reveal_in_finder": "menu.reveal_in_explorer",
    "hotkey.cmd": "hotkey.ctrl",
    "hotkey.option": "hotkey.alt",
    "settings.command": "settings.ctrl",
    "settings.option": "settings.alt",
    "clipboard.source.universal": "clipboard.source.device",
    "filter.source_phone": "filter.source_device",
}

# fully re-authored values per key, per language
OVERRIDES: dict[str, dict[str, str]] = {
    "menu.reveal_in_explorer": {
        "en": "Reveal in Explorer",
        "zh-Hans": "在资源管理器中显示",
        "zh-Hant": "在檔案總管中顯示",
        "ja": "エクスプローラーで表示",
        "ko": "탐색기에서 표시",
        "fr": "Afficher dans l'Explorateur",
    },
    "panel.shortcut_hint": {
        "en": "Enter: Paste  ·  ↑/↓: Navigate  ·  Esc: Close  ·  Ctrl+1...9: Quick Copy",
        "zh-Hans": "Enter：粘贴  ·  ↑/↓：导航  ·  Esc：关闭  ·  Ctrl+1...9：快捷复制",
        "zh-Hant": "Enter：貼上  ·  ↑/↓：導航  ·  Esc：關閉  ·  Ctrl+1...9：快捷複製",
        "ja": "Enter：貼り付け  ·  ↑/↓：移動  ·  Esc：閉じる  ·  Ctrl+1...9：クイックコピー",
        "ko": "Enter: 붙여넣기  ·  ↑/↓: 탐색  ·  Esc: 닫기  ·  Ctrl+1...9: 빠른 복사",
        "fr": "Entrée : coller  ·  ↑/↓ : naviguer  ·  Échap : fermer  ·  Ctrl+1...9 : copie rapide",
    },
    "panel.shortcut_hint_copy_only": {
        "en": "Enter: Copy  ·  ↑/↓: Navigate  ·  Esc: Close  ·  Ctrl+1...9: Quick Copy",
        "zh-Hans": "Enter：复制  ·  ↑/↓：导航  ·  Esc：关闭  ·  Ctrl+1...9：快捷复制",
        "zh-Hant": "Enter：複製  ·  ↑/↓：導航  ·  Esc：關閉  ·  Ctrl+1...9：快捷複製",
        "ja": "Enter：コピー  ·  ↑/↓：移動  ·  Esc：閉じる  ·  Ctrl+1...9：クイックコピー",
        "ko": "Enter: 복사  ·  ↑/↓: 탐색  ·  Esc: 닫기  ·  Ctrl+1...9: 빠른 복사",
        "fr": "Entrée : copier  ·  ↑/↓ : naviguer  ·  Échap : fermer  ·  Ctrl+1...9 : copie rapide",
    },
    "menu.command_c_copy": {
        "en": "ctrl+c copy",
        "zh-Hans": "ctrl+c 复制",
        "zh-Hant": "ctrl+c 複製",
        "ja": "ctrl+c コピー",
        "ko": "ctrl+c 복사",
        "fr": "copie ctrl+c",
    },
    "settings.launch_at_login_hint": {
        "en": "Runs automatically when you sign in to Windows.",
        "zh-Hans": "登录 Windows 后自动启动。",
        "zh-Hant": "登入 Windows 後自動啟動。",
        "ja": "Windows にサインインしたときに自動的に起動します。",
        "ko": "Windows에 로그인하면 자동으로 시작됩니다.",
        "fr": "Se lance automatiquement à l'ouverture de session Windows.",
    },
    "settings.sync": {
        "en": "Sync & Privacy",
        "zh-Hans": "同步与隐私",
        "zh-Hant": "同步與隱私",
        "ja": "同期とプライバシー",
        "ko": "동기화 및 개인정보",
        "fr": "Synchronisation et confidentialité",
    },
    "clipboard.source.device": {
        "en": "Device",
        "zh-Hans": "设备同步",
        "zh-Hant": "裝置同步",
        "ja": "デバイス同期",
        "ko": "기기 동기화",
        "fr": "Appareil",
    },
}

# brand-new keys that do not exist on macOS
NEW_KEYS: dict[str, dict[str, str]] = {
    "settings.capture_phone_clipboard": {
        "en": "Record phone clipboard",
        "zh-Hans": "记录手机剪贴板",
        "zh-Hant": "記錄手機剪貼簿",
        "ja": "スマートフォンのクリップボードを記録",
        "ko": "휴대폰 클립보드 기록",
        "fr": "Enregistrer le presse-papiers du téléphone",
    },
    "settings.capture_phone_clipboard_hint": {
        "en": "Save content from Windows Phone Link to SkyPaste history.",
        "zh-Hans": "将 Windows「手机连接」传来的复制内容保存到 SkyPaste 历史。",
        "zh-Hant": "將 Windows「手機連結」傳來的複製內容儲存至 SkyPaste 歷程記錄。",
        "ja": "Windows の「スマートフォン連携」から届いたコピー内容を SkyPaste の履歴に保存します。",
        "ko": "Windows 휴대폰과 연결을 통해 받은 복사 내용을 SkyPaste 기록에 저장합니다.",
        "fr": "Conserve dans SkyPaste le contenu reçu via Mobile connecté sur Windows.",
    },
    "settings.windows_clipboard_hint": {
        "en": "Manage Windows clipboard history (Win+V) and system clipboard sync.",
        "zh-Hans": "管理 Windows 的 Win+V 剪贴板历史和系统剪贴板同步。",
        "zh-Hant": "管理 Windows 的 Win+V 剪貼簿歷程記錄與系統剪貼簿同步。",
        "ja": "Windows のクリップボード履歴（Win+V）とシステムの同期を管理します。",
        "ko": "Windows 클립보드 기록(Win+V)과 시스템 클립보드 동기화를 관리합니다.",
        "fr": "Gère l’historique du presse-papiers Windows (Win+V) et sa synchronisation système.",
    },
    "about.title": {
        "en": "About SkyPaste",
        "zh-Hans": "关于 SkyPaste",
        "zh-Hant": "關於 SkyPaste",
        "ja": "SkyPaste について",
        "ko": "SkyPaste 정보",
        "fr": "À propos de SkyPaste",
    },
    "about.subtitle": {
        "en": "MIT license · Built for Windows 10 and 11",
        "zh-Hans": "MIT 许可证 · 为 Windows 10/11 打造",
        "zh-Hant": "MIT 授權 · 為 Windows 10/11 打造",
        "ja": "MIT ライセンス · Windows 10/11 向け",
        "ko": "MIT 라이선스 · Windows 10/11용",
        "fr": "Licence MIT · Conçu pour Windows 10 et 11",
    },
    "about.open_license": {
        "en": "View License",
        "zh-Hans": "查看许可证",
        "zh-Hant": "查看授權",
        "ja": "ライセンスを表示",
        "ko": "라이선스 보기",
        "fr": "Voir la licence",
    },
    "paste.foreground_failed": {
        "en": "Copied. The previous window could not be focused automatically — press Ctrl+V to paste.",
        "zh-Hans": "已复制。无法自动切回之前的窗口，请手动按 Ctrl+V 粘贴。",
        "zh-Hant": "已複製。無法自動切回之前的視窗，請手動按 Ctrl+V 貼上。",
        "ja": "コピーしました。前のウィンドウに自動で切り替えできませんでした。Ctrl+V で貼り付けてください。",
        "ko": "복사했습니다. 이전 창으로 자동 전환하지 못했습니다. Ctrl+V로 붙여넣으세요.",
        "fr": "Copié. Impossible de revenir automatiquement à la fenêtre précédente — collez avec Ctrl+V.",
    },
    "settings.panel_position": {
        "en": "Panel position",
        "zh-Hans": "面板位置",
        "zh-Hant": "面板位置",
        "ja": "パネル位置",
        "ko": "패널 위치",
        "fr": "Position du panneau",
    },
    "settings.ctrl": {
        "en": "Ctrl", "zh-Hans": "Ctrl", "zh-Hant": "Ctrl", "ja": "Ctrl", "ko": "Ctrl", "fr": "Ctrl",
    },
    "settings.alt": {
        "en": "Alt", "zh-Hans": "Alt", "zh-Hant": "Alt", "ja": "Alt", "ko": "Alt", "fr": "Alt",
    },
    "settings.win": {
        "en": "Win", "zh-Hans": "Win", "zh-Hant": "Win", "ja": "Win", "ko": "Win", "fr": "Win",
    },
    "panel_position.center": {
        "en": "Centered on screen",
        "zh-Hans": "屏幕居中",
        "zh-Hant": "螢幕置中",
        "ja": "画面中央",
        "ko": "화면 중앙",
        "fr": "Centré à l'écran",
    },
    "panel_position.cursor": {
        "en": "Follow cursor",
        "zh-Hans": "跟随鼠标",
        "zh-Hant": "跟隨游標",
        "ja": "カーソルに追従",
        "ko": "커서 따라가기",
        "fr": "Suivre le curseur",
    },
    "hotkey.register_failed": {
        "en": "This shortcut is taken by another app — pick a different combination.",
        "zh-Hans": "该快捷键已被其他程序占用，请更换组合。",
        "zh-Hant": "該快捷鍵已被其他程式佔用，請更換組合。",
        "ja": "このショートカットは他のアプリで使用中です。別の組み合わせを選んでください。",
        "ko": "이 단축키는 다른 프로그램이 사용 중입니다. 다른 조합을 선택하세요.",
        "fr": "Ce raccourci est déjà utilisé par une autre application — choisissez une autre combinaison.",
    },
    "panel_position.remember": {
        "en": "Remember last position",
        "zh-Hans": "记住上次位置",
        "zh-Hant": "記住上次位置",
        "ja": "前回の位置を記憶",
        "ko": "마지막 위치 기억",
        "fr": "Mémoriser la dernière position",
    },
}

LINE_RE = re.compile(r'^"((?:[^"\\]|\\.)+)"\s*=\s*"((?:[^"\\]|\\.)*)"\s*;\s*$')


def unescape(s: str) -> str:
    return (
        s.replace("\\\"", '"')
        .replace("\\n", "\n")
        .replace("\\t", "\t")
        .replace("\\\\", "\\")
    )


def escape_xml(s: str) -> str:
    return (
        s.replace("&", "&amp;")
        .replace("<", "&lt;")
        .replace(">", "&gt;")
        .replace('"', "&quot;")
    )


def parse_strings(path: str) -> dict:
    out = {}
    with open(path, encoding="utf-8") as f:
        for raw in f:
            line = raw.strip()
            if not line or line.startswith("//"):
                continue
            m = LINE_RE.match(line)
            if not m:
                continue
            out[unescape(m.group(1))] = unescape(m.group(2))
    return out


def build_table(lang: str) -> dict:
    table = parse_strings(os.path.join(STRINGS_DIR, f"{lang}.lproj", "Localizable.strings"))
    renamed = {}
    for k, v in table.items():
        if k.startswith(("settings.lan_sync", "settings.icloud_sync", "settings.universal_clipboard")) or k in {
            "clipboard.source.lan", "sync.received_from",
        }:
            continue
        nk = RENAMES.get(k, k)
        if nk is None:
            continue
        renamed[nk] = v
    for key, per_lang in OVERRIDES.items():
        if lang in per_lang:
            renamed[key] = per_lang[lang]
    for key, per_lang in NEW_KEYS.items():
        renamed[key] = per_lang[lang]
    return renamed


def write_resx(table: dict, path: str) -> None:
    lines = [
        '<?xml version="1.0" encoding="utf-8"?>',
        "<root>",
    ]
    for key in table:
        lines.append(f'  <data name="{escape_xml(key)}" xml:space="preserve"><value>{escape_xml(table[key])}</value></data>')
    lines.append("</root>")
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def main() -> int:
    os.makedirs(OUT_DIR, exist_ok=True)
    reference = build_table("en")
    for lang in LANGS:
        table = build_table(lang)
        if lang == "en":
            path = os.path.join(OUT_DIR, "Strings.resx")
        else:
            path = os.path.join(OUT_DIR, f"Strings.{lang}.resx")
        write_resx(table, path)
        missing = set(reference) - set(table)
        extra = set(table) - set(reference)
        print(f"{lang}: {len(table)} keys -> {path}" + (f" missing={sorted(missing)}" if missing else "") + (f" extra={sorted(extra)}" if extra else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
