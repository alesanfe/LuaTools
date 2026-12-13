#!/usr/bin/env python3
"""Validate the localization RESX files.

Checks every Strings.<tag>.resx against the English Strings.resx:
  - is well-formed XML
  - has EXACTLY the same set of <data> keys (no missing, no extra)
  - every value keeps the same set of {0}/{1}... placeholders as English (catches broken interpolation)

Exit code 1 if any problem is found. Run locally or in CI.
Usage: python scripts/check-i18n.py
"""
import re
import sys
import glob
import os
import xml.etree.ElementTree as ET

RES_DIR = os.path.join("src", "LuaTools.Presentation.Wpf", "Resources")
ENGLISH = os.path.join(RES_DIR, "Strings.resx")

DATA_RE = re.compile(r'<data name="([^"]+)" xml:space="preserve"><value>(.*?)</value></data>', re.S)
PLACEHOLDER_RE = re.compile(r'\{(\d+)\}')

# Keys that are DELIBERATELY English-only for now: the feature's UI is still settling, so translating
# it would just be rework. They're exempt from the "missing key" check (the app falls back to English
# per-key at runtime) but are still reported as a reminder.
#
# This list IS the handoff to the translation pass. When a feature's UI is final: translate its keys
# across every Strings.<tag>.resx, clear them from here, and this check goes back to demanding full
# parity. Anything left here is untranslated in all 29 languages.
# 2026-11: set cleared — all 815 keys are translated in every locale
# (scripts/fill-translations.py). Keep entries here only while a feature's
# UI is still moving; the parity check tolerates exactly what is listed.
PENDING_TRANSLATION: set[str] = {
    "Fixes_Toast_Installed",
    "Fixes_Toast_Installed_Body",
    "Mode_Revert_Title",
    "Mode_Revert_Desc",
    "Mode_Revert_BackupInfo",
    "Mode_Revert_NoBackupInfo",
    "Mode_Revert_Button",
    "Mode_Revert_Confirm_Title",
    "Mode_Revert_Confirm_Body",
    "Mode_Revert_CleanLuas",
    "Mode_Revert_CleanManifests",
    "Mode_Revert_Confirm",
    "Mode_Revert_Toast_Title",
    "Mode_Revert_Toast_Ok",
    "Mode_Revert_Toast_Partial",
    "Add_Fix_Available",
    "Add_Fix_Available_Tags",
    "Add_Fix_Open",    "Err_ModeRequiresNewerApp",
    "Mode_Status_Incompatible",
    "Recovery_Title",
    "Recovery_Startup_Body",
    "Recovery_Banner_Body",
    "Recovery_Review",
    "Recovery_Body",
    "Recovery_Details",
    "Recovery_NoPendingStep",
    "Recovery_Kind_InstallMode",
    "Recovery_Kind_RevertVanilla",
    "Recovery_Kind_Unknown",
    "Recovery_Kind_ApplyFix",
    "Recovery_Kind_RevertFix",
    "Recovery_Kind_RepairInstall",
    "Recovery_Repair_Ok",
    "Recovery_Repair_Failed",
    "Recovery_Resume",
    "Recovery_Revert",
    "Recovery_Later",
}

# Add a key here ONLY while its feature's UI is still moving, and clear it again
# as soon as the translations land. Anything listed is English-only for every user.

# ── UX-004: hardcoded user-visible strings in XAML ───────────────────────────
# These attributes must be bound or res:-localized; a literal Latin-alphabet value
# here is a bug the parity check can't see. Whitelisted values are proper nouns /
# acronyms that are identical in every language.
VISIBLE_ATTR_RE = re.compile(
    r'\b(?:Text|Content|Header|PlaceholderText|ToolTip|Title|Watermark)\s*=\s*"([^"{<]+)"')
HARDCODED_WHITELIST = {"DLC", "CloudRedirect", "LuaTools"}

SRC_DIR = os.path.join("src", "LuaTools.Presentation.Wpf")
KEY_USE_RE = re.compile(r'[A-Za-z_][A-Za-z0-9_]+')


def scan_hardcoded():
    """User-visible XAML attributes with a hardcoded literal value → violations."""
    violations = []
    for path in glob.glob(os.path.join(SRC_DIR, "**", "*.xaml"), recursive=True):
        text = open(path, encoding="utf-8").read()
        for m in VISIBLE_ATTR_RE.finditer(text):
            value = m.group(1).strip()
            if not value or value in HARDCODED_WHITELIST:
                continue
            if not re.search(r"[A-Za-z]", value):   # numbers, glyphs, arrows
                continue
            violations.append(f"{os.path.basename(path)}: hardcoded visible string '{value[:40]}'")
    return violations


def scan_unused_keys(base_keys):
    """Keys never referenced by name in any .cs/.xaml — dead-resource candidates.

    Report-only: keys looked up dynamically (Strings.Get(k), nameof chains) still
    contain the literal name in source, so anything reported here is truly cold.
    The corpus is ALL of src/ — Application/Infrastructure resolve IAppStrings via
    StringKey members defined in LuaTools.Domain, not in the Presentation project."""
    corpus = []
    for ext in ("*.cs", "*.xaml"):
        for path in glob.glob(os.path.join("src", "**", ext), recursive=True):
            if "Resources" in path and "Designer" in path:
                continue
            if os.path.basename(path) == "StringKey.cs":
                # Generated 1:1 from Strings.resx — it would mark every key "used" vacuously.
                # What counts is StringKey.X *references* in other files, not the enum's members.
                continue
            corpus.append(open(path, encoding="utf-8", errors="replace").read())
    blob = "\n".join(corpus)
    used = set(KEY_USE_RE.findall(blob))
    return sorted(base_keys - used)


def parse(path):
    """Return {key: value} for a RESX file (also raises if XML is malformed)."""
    text = open(path, encoding="utf-8").read()
    ET.fromstring(text)  # well-formedness check
    return dict(DATA_RE.findall(text))


def placeholders(value):
    return set(PLACEHOLDER_RE.findall(value))


def main():
    if not os.path.exists(ENGLISH):
        print(f"ERROR: {ENGLISH} not found (run from repo root)")
        return 1

    en = parse(ENGLISH)
    base_keys = set(en)
    problems = []

    for path in sorted(glob.glob(os.path.join(RES_DIR, "Strings.*.resx"))):
        name = os.path.basename(path)
        try:
            tr = parse(path)
        except ET.ParseError as e:
            problems.append(f"{name}: INVALID XML. {e}")
            continue

        missing = base_keys - set(tr) - PENDING_TRANSLATION
        extra = set(tr) - base_keys
        if missing:
            problems.append(f"{name}: missing {len(missing)} key(s): {', '.join(sorted(missing)[:10])}")
        if extra:
            problems.append(f"{name}: {len(extra)} unknown key(s): {', '.join(sorted(extra)[:10])}")

        # Placeholder parity (only for keys present in both).
        for k in base_keys & set(tr):
            if placeholders(en[k]) != placeholders(tr[k]):
                problems.append(
                    f"{name}: key '{k}' placeholder mismatch "
                    f"(en={sorted(placeholders(en[k]))} vs {sorted(placeholders(tr[k]))})")

            # Brand/technical terms must survive translation — machine translation renders
            # "Steam" as water vapor ("Dampf", "vapeur", "buhrar"...) and collapses "appid"
            # to "app", both of which actually shipped once (fill-translations.py).
            # qps-ploc is exempt: pseudolocalization mangles every token by design.
            if "qps-ploc" not in name:
                norm_tr = re.sub(r"[^a-z0-9]", "", tr[k].lower())
                norm_en = re.sub(r"[^a-z0-9]", "", en[k].lower())
                for term in ("steam", "appid"):
                    # substring match on the normalized source too — covers
                    # SteamCMD/SteamDB/addappid, where a word-boundary check would not.
                    if term in norm_en and term not in norm_tr:
                        problems.append(
                            f"{name}: key '{k}' lost brand term '{term}' in translation")

    # UX-004: hardcoded visible strings are failures — they're untranslatable at runtime.
    problems.extend(scan_hardcoded())

    count = len(glob.glob(os.path.join(RES_DIR, "Strings.*.resx")))
    if problems:
        print(f"i18n check FAILED ({len(problems)} problem(s) across {count} language files):")
        for p in problems:
            print("  -", p)
        return 1

    print(f"i18n check OK: {count} language files, {len(base_keys)} keys each, "
          f"XML valid, placeholders consistent.")

    pending = PENDING_TRANSLATION & base_keys
    if pending:
        print(f"\nNOTE: {len(pending)} key(s) are English-only by design and exempt from the parity "
              f"check (PENDING_TRANSLATION in this script). Translate them once the UI is final:")
        for k in sorted(pending):
            print("  -", k)
    stale = PENDING_TRANSLATION - base_keys
    if stale:
        print(f"\nNOTE: {len(stale)} PENDING_TRANSLATION entr(ies) no longer exist in Strings.resx. "
              f"Drop them from the list: {', '.join(sorted(stale))}")

    unused = scan_unused_keys(base_keys)
    if unused:
        print(f"\nNOTE: {len(unused)} key(s) not referenced anywhere in src/ — dead-resource "
              f"candidates (verify dynamic lookups before deleting):")
        for k in unused[:20]:
            print("  -", k)
        if len(unused) > 20:
            print(f"  … and {len(unused) - 20} more")
    return 0


if __name__ == "__main__":
    sys.exit(main())
