# -*- coding: utf-8 -*-
"""从 icon-map.json 生成 Resources/Battle/IconAssets.asset（Unity ScriptableObject YAML）。
IconAssets.asset 的 m_Script guid 指向 BattleIconSet.cs.meta。
"""
import json, os, re

ROOT = r"D:\清华课程\大一上\NLP\project"
SRC = os.path.join(ROOT, "game", "Assets", "Game", "Art", "UI", "Skills")
OUT = os.path.join(ROOT, "game", "Assets", "Game", "Resources", "Battle", "IconAssets.asset")
SCRIPT_GUID = "cd5fbc9c66df432d8271283218223141"

d = json.load(open(os.path.join(SRC, "icon-map.json"), encoding="utf-8"))

def guid_of(png):
    t = open(os.path.join(SRC, png + ".meta"), encoding="utf-8").read()
    m = re.search(r"^guid:\s*([0-9a-f]{32})", t, re.M)
    if not m:
        raise RuntimeError("no guid in " + png + ".meta")
    return m.group(1)

fill = guid_of("ship_hull_fill_mask.png")

lines = [
    "%YAML 1.1",
    "%TAG !u! tag:unity3d.com,2011:",
    "--- !u!114 &11400000",
    "MonoBehaviour:",
    "  m_ObjectHideFlags: 0",
    "  m_CorrespondingSourceObject: {fileID: 0}",
    "  m_PrefabInstance: {fileID: 0}",
    "  m_PrefabAsset: {fileID: 0}",
    "  m_GameObject: {fileID: 0}",
    "  m_Enabled: 1",
    "  m_EditorHideFlags: 0",
    "  m_Script: {fileID: 11500000, guid: %s, type: 3}" % SCRIPT_GUID,
    "  m_Name: IconAssets",
    "  m_EditorClassIdentifier: ",
    "  Icons:",
]
for i in d["icons"]:
    png = os.path.basename(i["file"])
    g = guid_of(png)
    lines += [
        "  - Id: " + i["id"],
        "    Solid: {fileID: 2800000, guid: %s, type: 3}" % g,
        "    Outline: {fileID: 2800000, guid: %s, type: 3}" % g,
        "    Ghost: {fileID: 2800000, guid: %s, type: 3}" % g,
        "    FillMask: {fileID: 2800000, guid: %s, type: 3}" % fill,
    ]
open(OUT, "w", encoding="utf-8", newline="\n").write("\n".join(lines) + "\n")
print("WROTE", OUT, "entries", len(d["icons"]))
