# -*- coding: utf-8 -*-
import os, io

G = {
 'fbx':'65d7e81612ac48719a0ddb2616b129c2' if False else '65d7e81612ac48719a0ddb2616b129c2',
 'mat':'b4bcc6233dca4779b7a1f6fe556de609' if False else 'b4bcc6233dca4779b7a1f6fe556de609',
}
# fix: use real values from make_assets
G['fbx']='65d7e81612ac48719a0ddb2616b129c2'
G['mat']='b4bcc6233dca4779b7a1f6fe556de609'
# NOTE above are intentionally placeholders; overwritten below by reading metas
import re
ROOT = r'D:\清华课程\大一上\NLP\project\game\Assets\Game'

def guid_of(rel):
    txt = io.open(os.path.join(ROOT, rel + '.meta'), encoding='utf-8').read()
    m = re.search(r'^guid:\s*([0-9a-f]{32})', txt, re.M)
    if not m: raise RuntimeError('no guid for ' + rel)
    return m.group(1)

fbx_guid = guid_of('Art/Battle/Cruiser.fbx')
mat_guid = guid_of('Art/Battle/Materials/Cruiser_Mat.mat')
prefab_guid = '41910dcd58fe47aea0fa9277266cd4c4'

# root(100000): Transform 400000, MeshFilter 3300000, MeshRenderer 2300000
prefab = '''%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!1 &100000
GameObject:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  serializedVersion: 6
  m_Component:
  - component: {fileID: 400000}
  - component: {fileID: 3300000}
  - component: {fileID: 2300000}
  m_Layer: 0
  m_Name: Cruiser_GCruiser
  m_TagString: Untagged
  m_Icon: {fileID: 0}
  m_NavMeshLayer: 0
  m_StaticEditorFlags: 0
  m_IsActive: 1
--- !u!4 &400000
Transform:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 100000}
  serializedVersion: 2
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalPosition: {x: 0, y: 0, z: 0}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_ConstrainProportionsScale: 0
  m_Children:
  - {fileID: 400010}
  - {fileID: 400011}
  - {fileID: 400012}
  - {fileID: 400013}
  - {fileID: 400014}
  - {fileID: 400015}
  - {fileID: 400016}
  m_Father: {fileID: 0}
  m_LocalEulerAnglesHint: {x: 0, y: 0, z: 0}
--- !u!33 &3300000
MeshFilter:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 100000}
  m_Mesh: {fileID: 4300000, guid: FBX_GUID, type: 3}
--- !u!23 &2300000
MeshRenderer:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 100000}
  m_Enabled: 1
  m_CastShadows: 1
  m_ReceiveShadows: 1
  m_DynamicOccludee: 1
  m_StaticShadowCaster: 0
  m_MotionVectors: 1
  m_LightProbeUsage: 1
  m_ReflectionProbeUsage: 1
  m_RayTracingMode: 2
  m_RayTraceProcedural: 0
  m_RenderingLayerMask: 1
  m_RendererPriority: 0
  m_Materials:
  - {fileID: 2100000, guid: MAT_GUID, type: 2}
  m_StaticBatchInfo:
    firstSubMesh: 0
    subMeshCount: 0
  m_StaticBatchRoot: {fileID: 0}
  m_ProbeAnchor: {fileID: 0}
  m_LightProbeVolumeOverride: {fileID: 0}
  m_ScaleInLightmap: 1
  m_ReceiveGI: 1
  m_PreserveUVs: 0
  m_IgnoreNormalsForChartDetection: 0
  m_ImportantGI: 0
  m_StitchLightmapSeams: 1
  m_SelectedEditorRenderState: 3
  m_MinimumChartSize: 4
  m_AutoUVMaxDistance: 0.5
  m_AutoUVMaxAngle: 89
  m_LightmapParameters: {fileID: 0}
  m_SortingLayerID: 0
  m_SortingLayer: 0
  m_SortingOrder: 0
  m_AdditionalVertexStreams: {fileID: 0}
'''.replace('FBX_GUID', fbx_guid).replace('MAT_GUID', mat_guid)

# anchors: bow=+Z, up=+Y, bbox X1.55 Y1.75 Z6.0 (half-length 3.0)
anchors = [
 ('Aim', 400010, 100010, (0.0, 0.35, 0.0)),
 ('Turret_Fore', 400011, 100011, (0.0, 0.5, 1.9)),
 ('Muzzle_Fore_L', 400012, 100012, (-0.25, 0.5, 2.4)),
 ('Muzzle_Fore_R', 400013, 100013, (0.25, 0.5, 2.4)),
 ('Engine_Main_L', 400014, 100014, (-0.4, 0.0, -2.7)),
 ('Engine_Main_R', 400015, 100015, (0.4, 0.0, -2.7)),
 ('Stern', 400016, 100016, (0.0, 0.0, -2.9)),
]
for name, tid, oid, (x,y,z) in anchors:
    prefab += '''--- !u!1 &%d
GameObject:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  serializedVersion: 6
  m_Component:
  - component: {fileID: %d}
  m_Layer: 0
  m_Name: HP_%s
  m_TagString: Untagged
  m_Icon: {fileID: 0}
  m_NavMeshLayer: 0
  m_StaticEditorFlags: 0
  m_IsActive: 1
--- !u!4 &%d
Transform:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: %d}
  serializedVersion: 2
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalPosition: {x: %s, y: %s, z: %s}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_ConstrainProportionsScale: 0
  m_Children: []
  m_Father: {fileID: 400000}
  m_LocalEulerAnglesHint: {x: 0, y: 0, z: 0}
''' % (oid, tid, name, tid, oid, x, y, z)

PF = os.path.join(ROOT, 'Resources', 'Battle', 'Cruiser.prefab')
io.open(PF, 'w', encoding='utf-8', newline='\n').write(prefab)
print('WROTE', os.path.relpath(PF, ROOT))
io.open(PF + '.meta', 'w', encoding='utf-8', newline='\n').write(
    'fileFormatVersion: 2\nguid: %s\nPrefabImporter:\n  externalObjects: {}\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n' % prefab_guid)
print('WROTE', os.path.relpath(PF, ROOT) + '.meta')
