# -*- coding: utf-8 -*-
"""生成僚机 Unity 资产：4 张 PBR 贴图 + .meta、FBX .meta、材质 .mat、Prefab。
Prefab 舰首 +Z、上 +Y、整舰 bbox 4.0(翼展) x 0.7(厚) x 3.2(长)，运行时由 ShipView 按 0.2 缩放。
"""
import os, io, shutil, re

G = {
 'fbx':'8d6b3ad8873840159504e554379e9ac1',
 'albedo':'6ce0c8f81e5d4e5a9893ee93001708e2',
 'normal':'61cd40b747c842d5951d82697b78e2b1',
 'metallic':'6e26daa73c6141a1901b0b75a7d3312f',
 'roughness':'3177ca02558b4b3e99b85d9fce2d9a45',
 'mat':'901f668b9c534198aea4428da1afb228',
 'prefab':'95628c49de09400cba01a5b72aada695',
}
ROOT = r'D:\清华课程\大一上\NLP\project\game\Assets\Game'
ART = os.path.join(ROOT,'Art','Battle')
TEX = os.path.join(ART,'Textures')
MATD = os.path.join(ART,'Materials')
RESB = os.path.join(ROOT,'Resources','Battle')
SRC = r'D:\清华课程\大一上\NLP\project\art-source\border-recon\models\wingman\hero_hy31\obj_extracted'

def w(p,s):
    io.open(p,'w',encoding='utf-8',newline='\n').write(s)
    print('WROTE', os.path.relpath(p, ROOT))

for src,dst in [
 ('texture_pbr_20250901.png','Wingman_Albedo.png'),
 ('texture_pbr_20250901_normal.png','Wingman_Normal.png'),
 ('texture_pbr_20250901_metallic.png','Wingman_Metallic.png'),
 ('texture_pbr_20250901_roughness.png','Wingman_Roughness.png'),
]:
    shutil.copyfile(os.path.join(SRC,src), os.path.join(TEX,dst))
    print('COPIED',dst)

def tex_meta(g, normal=False):
    return '''fileFormatVersion: 2
guid: %s
TextureImporter:
  internalIDToNameTable: []
  externalObjects: {}
  serializedVersion: 11
  mipmaps:
    mipMapMode: 0
    enableMipMap: 1
    sRGBTexture: %s
    linearTexture: %s
    fadeOut: 0
    borderMipMap: 0
    mipMapsPreserveCoverage: 0
    alphaTestReferenceValue: 0.5
    mipMapFadeDistanceStart: 1
    mipMapFadeDistanceEnd: 3
  bumpmap:
    convertToNormalMap: 0
    externalNormalMap: 0
    heightScale: 0.25
    normalMapFilter: 0
  isReadable: 0
  streamingMipmaps: 0
  streamingMipmapsPriority: 0
  vTOnly: 0
  ignoreMasterTextureLimit: 0
  grayScaleToAlpha: 0
  generateCubemap: 6
  cubemapConvolution: 0
  seamlessCubemap: 0
  textureFormat: 1
  maxTextureSize: 2048
  textureSettings:
    serializedVersion: 2
    filterMode: 1
    aniso: 4
    mipBias: 0
    wrapU: 0
    wrapV: 0
    wrapW: 0
  nPOTScale: 1
  lightmap: 0
  compressionQuality: 50
  spriteMode: 0
  spriteExtrude: 1
  spriteMeshType: 1
  alignment: 0
  spritePivot: {x: 0.5, y: 0.5}
  spritePixelsToUnits: 100
  spriteBorder: {x: 0, y: 0, z: 0, w: 0}
  spriteGenerateFallbackPhysicsShape: 1
  alphaUsage: 1
  alphaIsTransparency: 0
  spriteTessellationDetail: -1
  textureType: %d
  textureShape: 1
  singleChannelComponent: 0
  flipbookRows: 1
  flipbookColumns: 1
  maxTextureSizeSet: 0
  compressionQualitySet: 0
  textureFormatSet: 0
  ignorePngGamma: 0
  applyGammaDecoding: 0
  platformSettings:
  - serializedVersion: 3
    buildTarget: DefaultTexturePlatform
    maxTextureSize: 2048
    resizeAlgorithm: 0
    textureFormat: -1
    textureCompression: 1
    compressionQuality: 50
    crunchedCompression: 0
    allowsAlphaSplitting: 0
    overridden: 0
    androidETC2FallbackOverride: 0
    forceMaximumCompressionQuality_BC6H_BC7: 0
  spriteSheet:
    serializedVersion: 2
    sprites: []
    outline: []
    physicsShape: []
    bones: []
    spriteID:
    internalID: 0
    vertices: []
    indices: []
    edges: []
    weights: []
    secondaryTextures: []
    nameFileIdTable: {}
  userData:
  assetBundleName:
  assetBundleVariant:
''' % (g, '0' if normal else '1', '1' if normal else '0', 1 if normal else 0)

for fn,key,nrm in [
 ('Wingman_Albedo.png','albedo',False),
 ('Wingman_Normal.png','normal',True),
 ('Wingman_Metallic.png','metallic',False),
 ('Wingman_Roughness.png','roughness',False),
]:
    w(os.path.join(TEX,fn+'.meta'), tex_meta(G[key],nrm))

fbx_meta='''fileFormatVersion: 2
guid: %s
ModelImporter:
  serializedVersion: 22200
  internalIDToNameTable: []
  externalObjects: {}
  materialImportMode: 0
  materialName: 0
  materialSearchLocation: 1
  isReadable: 0
  meshCompression: 0
  addCollider: 0
  importVisibility: 0
  importBlendShapes: 1
  importCameras: 0
  importLights: 0
  fileScaleUsed: 1
  morphNormalThreshold: 0
  importAnimation: 0
  copyAvatar: 0
  humanoidSlaveAvatar: {fileID: 0}
  globalScale: 1
  useFileScale: 1
  bakeAxisConversion: 0
  preserveHierarchy: 0
  sortHierarchyByName: 1
  importAnimatedCustomProperties: 0
  importConstraints: 0
  animationType: 2
  motionNodeName:
  resampleCurves: 1
  sniffHierarchy: 0
  animationCompression: 1
  animationRotationError: 0.5
  animationPositionError: 0.5
  animationScaleError: 0.5
  animationWrapMode: 0
  extraExposedTransformPaths: []
  extraUserProperties: []
  clipAnimations: []
  meshes:
    lODScreenPercentages: []
    globalScale: 1
    meshCompression: 0
    addCollider: 0
    addVertexColor: 0
    importBlendShapes: 1
    preserveHierarchy: 0
    sortHierarchyByName: 1
    importNormals: 1
    importNormalsAndTangents: 1
    importTangents: 1
    weldVertices: 1
    minBoneWeight: 0.001
    manualWrapping: 0
  tangentSpace:
    tangentImportMode: 3
    normalImportMode: 1
    normalCalculationMode: 1
  materialDescription:
    materialImportMode: 0
  userData:
  assetBundleName:
  assetBundleVariant:
''' % G['fbx']
w(os.path.join(ART,'Wingman.fbx.meta'), fbx_meta)

mat='''%%YAML 1.1
%%TAG !u! tag:unity3d.com,2011:
--- !u!21 &2100000
Material:
  serializedVersion: 6
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_Name: Wingman_Mat
  m_Shader: {fileID: 46, guid: 0000000000000000f000000000000000, type: 0}
  m_ShaderKeywords: _METALLICSPECGLOSSMAP _NORMALMAP
  m_LightmapFlags: 4
  m_EnableInstancingVariants: 0
  m_DoubleSidedGI: 0
  m_CustomRenderQueue: -1
  stringTagMap: {}
  disabledShaderPasses: []
  m_SavedProperties:
    serializedVersion: 3
    m_TexEnvs:
    - _MainTex:
        m_Texture: {fileID: 2800000, guid: %s, type: 3}
        m_Scale: {x: 1, y: 1}
        m_Offset: {x: 0, y: 0}
    - _BumpMap:
        m_Texture: {fileID: 2800000, guid: %s, type: 3}
        m_Scale: {x: 1, y: 1}
        m_Offset: {x: 0, y: 0}
    - _MetallicGlossMap:
        m_Texture: {fileID: 2800000, guid: %s, type: 3}
        m_Scale: {x: 1, y: 1}
        m_Offset: {x: 0, y: 0}
    - _OcclusionMap:
        m_Texture: {fileID: 2800000, guid: %s, type: 3}
        m_Scale: {x: 1, y: 1}
        m_Offset: {x: 0, y: 0}
    m_Ints: []
    m_Floats:
    - _BumpScale: 0.6
    - _Cutoff: 0.5
    - _DetailNormalMapScale: 1
    - _DstBlend: 0
    - _GlossMapScale: 0.35
    - _Glossiness: 0.35
    - _Metallic: 0.75
    - _Mode: 0
    - _OcclusionStrength: 0.6
    - _SmoothnessTextureChannel: 1
    - _SrcBlend: 1
    - _UVSec: 0
    - _ZWrite: 1
    m_Colors:
    - _Color: {r: 1, g: 1, b: 1, a: 1}
    - _EmissionColor: {r: 0, g: 0, b: 0, a: 1}
  m_BuildTextureStacks: []
''' % (G['albedo'], G['normal'], G['metallic'], G['roughness'])
w(os.path.join(MATD,'Wingman_Mat.mat'), mat)
w(os.path.join(MATD,'Wingman_Mat.mat.meta'),
  'fileFormatVersion: 2\nguid: %s\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 2100000\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n' % G['mat'])

def guid_of(rel):
    txt = io.open(os.path.join(ROOT, rel + '.meta'), encoding='utf-8').read()
    m = re.search(r'^guid:\s*([0-9a-f]{32})', txt, re.M)
    return m.group(1)
fbx_guid = guid_of('Art/Battle/Wingman.fbx')
mat_guid = guid_of('Art/Battle/Materials/Wingman_Mat.mat')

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
  m_Name: Wingman_UWingman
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

# 锚点：整舰翼展 4.0(半 2.0)、长 3.2(半 1.6)、厚 0.7(半 0.35)，舰首 +Z。
anchors = [
 ('Aim', 400010, 100010, (0.0, 0.2, 0.0)),
 ('Turret_Fore', 400011, 100011, (0.0, 0.2, 1.0)),
 ('Muzzle_Fore_L', 400012, 100012, (-0.3, 0.2, 1.3)),
 ('Muzzle_Fore_R', 400013, 100013, (0.3, 0.2, 1.3)),
 ('Engine_Main_L', 400014, 100014, (-0.6, 0.0, -1.4)),
 ('Engine_Main_R', 400015, 100015, (0.6, 0.0, -1.4)),
 ('Stern', 400016, 100016, (0.0, 0.0, -1.55)),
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

PF = os.path.join(RESB, 'Wingman.prefab')
io.open(PF, 'w', encoding='utf-8', newline='\n').write(prefab)
print('WROTE', os.path.relpath(PF, ROOT))
io.open(PF+'.meta', 'w', encoding='utf-8', newline='\n').write(
    'fileFormatVersion: 2\nguid: %s\nPrefabImporter:\n  externalObjects: {}\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n' % G['prefab'])
print('WROTE', os.path.relpath(PF, ROOT)+'.meta')
print('DONE assets')
