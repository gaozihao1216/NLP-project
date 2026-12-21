# -*- coding: utf-8 -*-
import os, io, shutil

G = {
 'fbx':'65d7e81612ac48719a0ddb2616b129c2',
 'albedo':'ef363e3b6bb84e72861e30bc09470deb',
 'normal':'803c751eea6f4061997a6a06bdff9636',
 'metallic':'742458d0d5e4488993b741c8b326da55',
 'roughness':'c1152b98a5234cd58c9467efc6586271',
 'mat':'b4bcc6233dca4779b7a1f6fe556de609',
 'prefab':'41910dcd58fe47aea0fa927726660cd4',
}
ROOT = r'D:\清华课程\大一上\NLP\project\game\Assets\Game'
ART = os.path.join(ROOT,'Art','Battle')
TEX = os.path.join(ART,'Textures')
MATD = os.path.join(ART,'Materials')
SRC = r'D:\清华课程\大一上\NLP\project\art-source\border-recon\models\cruiser\hero_hy31\obj_extracted'

def w(p,s):
    io.open(p,'w',encoding='utf-8',newline='\n').write(s)
    print('WROTE', os.path.relpath(p, ROOT))

# 1. copy 4 PBR textures
for src,dst in [
 ('texture_pbr_20250901.png','Cruiser_Albedo.png'),
 ('texture_pbr_20250901_normal.png','Cruiser_Normal.png'),
 ('texture_pbr_20250901_metallic.png','Cruiser_Metallic.png'),
 ('texture_pbr_20250901_roughness.png','Cruiser_Roughness.png'),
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
    indices:
    edges: []
    weights: []
    secondaryTextures: []
    nameFileIdTable: {}
  userData:
  assetBundleName:
  assetBundleVariant:
''' % (g, '0' if normal else '1', '1' if normal else '0', 1 if normal else 0)

for fn,key,nrm in [
 ('Cruiser_Albedo.png','albedo',False),
 ('Cruiser_Normal.png','normal',True),
 ('Cruiser_Metallic.png','metallic',False),
 ('Cruiser_Roughness.png','roughness',False),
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
w(os.path.join(ART,'Cruiser.fbx.meta'), fbx_meta)

mat='''%%YAML 1.1
%%TAG !u! tag:unity3d.com,2011:
--- !u!21 &2100000
Material:
  serializedVersion: 6
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_Name: Cruiser_Mat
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
w(os.path.join(MATD,'Cruiser_Mat.mat'), mat)
w(os.path.join(MATD,'Cruiser_Mat.mat.meta'),
  'fileFormatVersion: 2\nguid: %s\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 2100000\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n' % G['mat'])

print('DONE assets')
