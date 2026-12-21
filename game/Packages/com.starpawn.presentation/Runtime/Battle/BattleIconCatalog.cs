using System;
using System.Collections.Generic;
using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;
using EntityId = StarPawn.Foundation.EntityId;

namespace StarPawn.Presentation
{
    [Serializable]
    public sealed class BattleIconAsset
    {
        public string Id;
        public Texture2D Solid;
        public Texture2D Outline;
        public Texture2D Ghost;
        public Texture2D FillMask;
    }

    public enum BattleIconStyle { Solid, Outline, Ghost, FillMask }

    /// <summary>美术资源的稳定语义 ID。注册正式 PNG 时按这些 ID 绑定，不用改绘制代码。</summary>
    public static class BattleIconIds
    {
        public const string GenericContact = "contact.generic";
        public const string Battleship = "ship.battleship";
        public const string Cruiser = "ship.cruiser";
        public const string Destroyer = "ship.destroyer";
        public const string Patrol = "ship.patrol";
        public const string Wingman = "ship.wingman";
        public const string Obstacle = "terrain.rock";

        /// <summary>接触信号通道角标（叠在世界/地图敌舰图标右下角）。</summary>
        public const string SignalOptical = "signal.optical";
        public const string SignalThermal = "signal.thermal";
        public const string SignalElectromagnetic = "signal.electromagnetic";

        /// <summary>接触的发现通道 → 通道徽标语义 ID。None 返回 null（不画角标）。</summary>
        public static string ChannelIcon(DetectionChannel channel)
        {
            switch (channel)
            {
                case DetectionChannel.Optical: return SignalOptical;
                case DetectionChannel.Thermal: return SignalThermal;
                case DetectionChannel.Electromagnetic: return SignalElectromagnetic;
                default: return null;
            }
        }

        /// <summary>精确舰型 ID 优先；无资产时退到舰种语义 ID。</summary>
        public static string ResolveShipId(ContentId definition, bool flagship, UnitKind unitKind)
        {
            string id = definition.ToString();
            switch (id)
            {
                case "ship.battleship": return Battleship;
                case "ship.g_cruiser": return Cruiser;
                case "ship.d_destroyer": return Destroyer;
                case "ship.a_patrol":
                case "ship.u_patrol_craft": return Patrol;
                case "ship.u_wingman": return Wingman;
            }
            if (unitKind == UnitKind.Wingman) return Wingman;
            if (unitKind == UnitKind.PatrolCraft) return Patrol;
            // 未知非旗舰退到巡逻舰剪影（旧 ship.light / ship.flagship 已删除）。
            return flagship ? Battleship : Patrol;
        }
    }

    /// <summary>图标绘制上下文。表现层只传当前显示状态，不把规则快照塞进资源目录。</summary>
    public readonly struct BattleIconDisplayContext
    {
        public readonly bool Scoped;
        public readonly bool MapOpen;
        public readonly EntityId PlayerShipId;
        public readonly EntityId LockedTargetId;
        public readonly EntityId SelectedFlagshipId;
        public readonly EntityId InspectedId;

        public BattleIconDisplayContext(bool scoped, bool mapOpen, EntityId playerShipId,
            EntityId lockedTargetId, EntityId selectedFlagshipId, EntityId inspectedId)
        {
            Scoped = scoped;
            MapOpen = mapOpen;
            PlayerShipId = playerShipId;
            LockedTargetId = lockedTargetId;
            SelectedFlagshipId = selectedFlagshipId;
            InspectedId = inspectedId;
        }
    }

    /// <summary>一次图标绘制所需的全部表现参数。地图强制 ShowHealthBar=false。</summary>
    public readonly struct BattleIconVisual
    {
        public readonly bool Visible;
        public readonly string IconId;
        public readonly string FallbackIconId;
        public readonly BattleIconStyle Style;
        public readonly Color Tint;
        public readonly bool ShowHealthBar;
        public readonly float Health01;
        public readonly bool DrawSelectionFrame;
        public readonly bool DrawLockFrame;
        /// <summary>敌舰接触的发现通道；友军 / 残影为 None（不画通道角标）。</summary>
        public readonly DetectionChannel Channel;

        public BattleIconVisual(bool visible, string iconId, string fallbackIconId, BattleIconStyle style,
            Color tint, bool showHealthBar = false, float health01 = 0f,
            bool drawSelectionFrame = false, bool drawLockFrame = false,
            DetectionChannel channel = DetectionChannel.None)
        {
            Visible = visible;
            IconId = iconId;
            FallbackIconId = fallbackIconId;
            Style = style;
            Tint = tint;
            ShowHealthBar = showHealthBar;
            Health01 = health01;
            DrawSelectionFrame = drawSelectionFrame;
            DrawLockFrame = drawLockFrame;
            Channel = channel;
        }

        public static BattleIconVisual Hidden => new BattleIconVisual(false, null, null,
            BattleIconStyle.Solid, Color.white);
    }

    /// <summary>望远镜开启时隐藏全部 UI 图标；地图打开时隐藏 3D 视野图标。</summary>
    public interface IBattleIconVisibilityPolicy
    {
        bool ShowWorldIcons(BattleIconDisplayContext context);
        bool ShowMapIcons(BattleIconDisplayContext context);
        bool ShowHudIcons(BattleIconDisplayContext context);
    }

    public sealed class DefaultBattleIconVisibilityPolicy : IBattleIconVisibilityPolicy
    {
        public bool ShowWorldIcons(BattleIconDisplayContext context) => !context.Scoped && !context.MapOpen;
        public bool ShowMapIcons(BattleIconDisplayContext context) => !context.Scoped;
        public bool ShowHudIcons(BattleIconDisplayContext context) => !context.Scoped;
    }

    /// <summary>
    /// 3D 视野图标样式出口。敌舰只从 PlayerContacts 生成，因此友舰共享发现也能显示；
    /// 是否在自身射程内由当前操舰的锁定查询决定。
    /// </summary>
    public interface IWorldIconStyleResolver
    {
        bool TryResolveShip(ShipSnapshot ship, BattleIconDisplayContext context, out BattleIconVisual visual);
        bool TryResolveContact(PlayerContactSnapshot contact, BattleIconDisplayContext context, out BattleIconVisual visual);
    }

    public sealed class DefaultWorldIconStyleResolver : IWorldIconStyleResolver
    {
        private static readonly Color AllyTint = new Color(0.38f, 0.78f, 1f);
        private static readonly Color EnemyTint = new Color(1f, 0.55f, 0.4f);
        private readonly Func<EntityId, EntityId, CommandResult> _lockCheck;
        private readonly IBattleIconVisibilityPolicy _visibility;

        public DefaultWorldIconStyleResolver(Func<EntityId, EntityId, CommandResult> lockCheck,
            IBattleIconVisibilityPolicy visibility = null)
        {
            _lockCheck = lockCheck;
            _visibility = visibility ?? new DefaultBattleIconVisibilityPolicy();
        }

        public bool TryResolveShip(ShipSnapshot ship, BattleIconDisplayContext context, out BattleIconVisual visual)
        {
            visual = BattleIconVisual.Hidden;
            if (!_visibility.ShowWorldIcons(context) || ship == null || !ship.IsAlive || !ship.IsAlly) return false;
            if (ship.ShipId == context.PlayerShipId) return false;
            string fallback = BattleIconIds.ResolveShipId(ship.DefinitionId,
                ship.Role == SquadRole.Flagship, ship.UnitKind);
            visual = new BattleIconVisual(true, ship.DefinitionId.ToString(), fallback, BattleIconStyle.Solid,
                AllyTint, true, Mathf.Clamp01(ship.Health01), false, context.LockedTargetId == ship.ShipId);
            return true;
        }

        public bool TryResolveContact(PlayerContactSnapshot contact, BattleIconDisplayContext context, out BattleIconVisual visual)
        {
            visual = BattleIconVisual.Hidden;
            if (!_visibility.ShowWorldIcons(context) || contact.Visibility != VisibilityState.Detected) return false;
            if (context.PlayerShipId.IsEmpty || _lockCheck == null) return false;
            var check = _lockCheck(context.PlayerShipId, contact.ShipId);
            if (!check.Success) return false;
            string definition = contact.KnownDefinitionId.ToString();
            if (string.IsNullOrEmpty(definition)) definition = BattleIconIds.GenericContact;
            string fallback = definition == BattleIconIds.GenericContact
                ? BattleIconIds.GenericContact
                : BattleIconIds.ResolveShipId(contact.KnownDefinitionId, false, UnitKind.Core);
            visual = new BattleIconVisual(true, definition, fallback, BattleIconStyle.Solid, EnemyTint,
                contact.HullIntegrity01.HasValue, Mathf.Clamp01(contact.HullIntegrity01 ?? 0f),
                false, context.LockedTargetId == contact.ShipId, contact.DetectedBy);
            return true;
        }
    }

    /// <summary>战术地图图标样式出口：同一套 IconId，但强制不显示血量。</summary>
    public interface IMapIconStyleResolver
    {
        bool TryResolve(TacticalMapEntry entry, BattleIconDisplayContext context, out BattleIconVisual visual);
    }

    public sealed class DefaultMapIconStyleResolver : IMapIconStyleResolver
    {
        private static readonly Color AllyTint = new Color(0.38f, 0.78f, 1f);
        private static readonly Color EnemyTint = new Color(1f, 0.52f, 0.38f);
        private static readonly Color GhostTint = new Color(0.65f, 0.69f, 0.75f);
        private static readonly Color ObstacleTint = new Color(0.65f, 0.58f, 0.46f);
        private readonly IBattleIconVisibilityPolicy _visibility;

        public DefaultMapIconStyleResolver(IBattleIconVisibilityPolicy visibility = null)
        {
            _visibility = visibility ?? new DefaultBattleIconVisibilityPolicy();
        }

        public bool TryResolve(TacticalMapEntry entry, BattleIconDisplayContext context, out BattleIconVisual visual)
        {
            visual = BattleIconVisual.Hidden;
            if (!_visibility.ShowMapIcons(context) || entry == null) return false;
            bool selected = entry.Id == context.InspectedId || entry.Id == context.SelectedFlagshipId;
            bool locked = !entry.IsGhost && entry.Id == context.LockedTargetId;
            if (entry.IsObstacle)
            {
                visual = new BattleIconVisual(true, BattleIconIds.Obstacle, BattleIconIds.Obstacle,
                    BattleIconStyle.Solid, ObstacleTint);
                return true;
            }
            if (entry.IsAlly)
            {
                string fallback = BattleIconIds.ResolveShipId(entry.DefinitionId, entry.IsFlagship, entry.UnitKind);
                visual = new BattleIconVisual(true, entry.DefinitionId.ToString(), fallback,
                    BattleIconStyle.Solid, AllyTint, false, 0f, selected, locked);
                return true;
            }
            if (entry.Visibility == VisibilityState.Unknown) return false;
            if (entry.IsGhost)
            {
                visual = new BattleIconVisual(true, BattleIconIds.GenericContact, BattleIconIds.GenericContact,
                    BattleIconStyle.Ghost, GhostTint, false, 0f, selected, false);
                return true;
            }
            string id = entry.DefinitionId.ToString();
            if (string.IsNullOrEmpty(id)) id = BattleIconIds.GenericContact;
            string enemyFallback = id == BattleIconIds.GenericContact
                ? BattleIconIds.GenericContact
                : BattleIconIds.ResolveShipId(entry.DefinitionId, false, entry.UnitKind);
            visual = new BattleIconVisual(true, id, enemyFallback,
                entry.FireControlAvailable ? BattleIconStyle.Solid : BattleIconStyle.Outline,
                EnemyTint, false, 0f, selected, locked, entry.DetectedBy);
            return true;
        }
    }

    public sealed class BattleIconCatalog : IDisposable
    {
        private readonly Dictionary<string, BattleIconAsset> _assets = new Dictionary<string, BattleIconAsset>();
        private readonly Dictionary<string, BattleIconAsset> _placeholders = new Dictionary<string, BattleIconAsset>();
        private readonly List<Texture2D> _generated = new List<Texture2D>();
        private readonly Dictionary<Texture2D, Texture2D> _grayCache = new Dictionary<Texture2D, Texture2D>();

        public void Register(BattleIconAsset[] assets)
        {
            if (assets == null) return;
            foreach (var asset in assets)
                if (asset != null && !string.IsNullOrEmpty(asset.Id)) _assets[asset.Id] = asset;
        }

        public Texture2D Ship(ContentId definition, bool flagship, BattleIconStyle style)
        {
            return Ship(definition, flagship, UnitKind.Core, style);
        }

        /// <summary>精确配置 ID 优先；缺图时退到舰种语义图，再退到通用接触点。</summary>
        public Texture2D Ship(ContentId definition, bool flagship, UnitKind unitKind, BattleIconStyle style)
        {
            string id = definition.ToString();
            string fallback = BattleIconIds.ResolveShipId(definition, flagship, unitKind);
            return Resolve(id, fallback, style);
        }

        public Texture2D Resolve(string id, string fallback, BattleIconStyle style = BattleIconStyle.Solid)
        {
            if (!string.IsNullOrEmpty(id) && _assets.TryGetValue(id, out var actual))
            {
                var texture = Variant(actual, style);
                if (texture != null) return texture;
            }
            if (_assets.TryGetValue(fallback, out var baseAsset))
            {
                var texture = Variant(baseAsset, style);
                if (texture != null) return texture;
            }
            if (!_placeholders.TryGetValue(fallback, out var icon))
            {
                string[] pattern = Pattern(fallback);
                icon = new BattleIconAsset
                {
                    Solid = Generate(pattern, BattleIconStyle.Solid),
                    Outline = Generate(pattern, BattleIconStyle.Outline),
                    Ghost = Generate(pattern, BattleIconStyle.Ghost)
                };
                icon.FillMask = icon.Solid;
                _placeholders.Add(fallback, icon);
            }
            return Variant(icon, style);
        }

        /// <summary>
        /// 灰度变体：未就绪（冷却 / 禁用 / 装填中 / 无此武器）的图标用去饱和贴图表示。
        /// IMGUI 的 GUI.color 只能乘色，做不出真正的去饱和，所以按源贴图懒生成并缓存；
        /// 源 PNG 需在导入设置里打开 Read/Write（isReadable=1）。贴图不可读时退回原图。
        /// </summary>
        public Texture2D ResolveGray(string id, string fallback = null)
        {
            var source = Resolve(id, fallback);
            if (source == null) return null;
            if (_grayCache.TryGetValue(source, out var cached)) return cached;

            Color32[] pixels;
            try { pixels = source.GetPixels32(); }
            catch { return source; }

            for (int i = 0; i < pixels.Length; i++)
            {
                byte gray = (byte)((pixels[i].r * 77 + pixels[i].g * 150 + pixels[i].b * 29) >> 8);
                pixels[i] = new Color32(gray, gray, gray, pixels[i].a);
            }
            var grayTexture = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false)
            {
                filterMode = source.filterMode, wrapMode = source.wrapMode
            };
            grayTexture.SetPixels32(pixels);
            grayTexture.Apply();
            _generated.Add(grayTexture);
            _grayCache[source] = grayTexture;
            return grayTexture;
        }

        private static Texture2D Variant(BattleIconAsset icon, BattleIconStyle style)
        {
            switch (style)
            {
                case BattleIconStyle.Outline: return icon.Outline;
                case BattleIconStyle.Ghost: return icon.Ghost;
                case BattleIconStyle.FillMask: return icon.FillMask != null ? icon.FillMask : icon.Solid;
                default: return icon.Solid;
            }
        }

        private Texture2D Generate(string[] rows, BattleIconStyle style)
        {
            int size = rows.Length;
            var pixels = new Color32[size * size];
            bool Filled(int x, int y) => x >= 0 && y >= 0 && x < size && y < size && rows[y][x] == '#';
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    if (!Filled(x, y)) continue;
                    bool edge = !Filled(x - 1, y) || !Filled(x + 1, y) || !Filled(x, y - 1) || !Filled(x, y + 1);
                    if (style == BattleIconStyle.Solid || (edge && (style != BattleIconStyle.Ghost || (x + y) % 3 != 0)))
                        pixels[(size - 1 - y) * size + x] = new Color32(255, 255, 255, 255);
                }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            texture.SetPixels32(pixels);
            texture.Apply();
            _generated.Add(texture);
            return texture;
        }

        private static string[] Pattern(string id)
        {
            switch (id)
            {
                case BattleIconIds.Battleship: return new[] { "....#....", "...###...", "...###...", "..#####..", "..#####..", "..#####..", ".#######.", ".#######.", ".##.#.##." };
                case BattleIconIds.Cruiser: return new[] { "...###...", "...###...", "..#####..", "..#####..", "..#####..", ".#######.", ".#######.", ".##.#.##.", "..#.#.#.." };
                case BattleIconIds.Destroyer: return new[] { ".........", "....#....", "...###...", "..#####..", ".#######.", "#########", "###.#.###", "#.......#", "........." };
                case BattleIconIds.Patrol: return new[] { ".........", "....#....", "...###...", "..#####..", "..#####..", ".#######.", "##.###.##", "#.......#", "........." };
                case BattleIconIds.Wingman: return new[] { ".........", "..#...#..", "..#...#..", ".###.###.", ".###.###.", "#########", "##.###.##", "#...#...#", "........." };
                case BattleIconIds.SignalOptical: return new[] { ".........", "..#####..", ".#..#..#.", "#..###..#", "#..###..#", "#..###..#", ".#..#..#.", "..#####..", "........." };
                case BattleIconIds.SignalThermal: return new[] { "...###...", "...###...", "...###...", "...###...", "...###...", "..#####..", ".#######.", ".#######.", "..#####.." };
                case BattleIconIds.SignalElectromagnetic: return new[] { ".....##..", "....##...", "...##....", "..#####..", "....##...", "...##....", "..##.....", ".##......", "........." };
                case BattleIconIds.Obstacle: return new[] { ".........", "...###...", "..#####..", ".######..", ".#######.", ".#######.", "..#####..", "...###...", "........." };
                case BattleIconIds.GenericContact: return new[] { "....#....", "...###...", "..#####..", ".#######.", "#########", ".#######.", "..#####..", "...###...", "....#...." };
                case BattleHudData.HeatFlare: return new[] { "#...#...#", ".#..#..#.", "..#.#.#..", "...###...", "#########", "...###...", "..#.#.#..", ".#..#..#.", "#...#...#" };
                case BattleHudData.Jam: return new[] { ".........", "####..###", ".........", ".###.###.", "....#....", ".###.###.", ".........", "###..####", "........." };
                case BattleHudData.ActiveSensor: return new[] { "....#....", "...##..#.", "..##....#", ".##...#.#", "#########", ".##...#.#", "..##....#", "...##..#.", "....#...." };
                case BattleHudData.Wingman: return new[] { ".........", "..#...#..", "..#...#..", ".###.###.", ".###.###.", "#########", "##.###.##", "#...#...#", "........." };
                case BattleHudData.WeaponCannon: return new[] { "....#....", "...###...", "..#####..", ".#######.", "#########", "###...###", "##.....##", "#.......#", "........." };
                case BattleHudData.WeaponSecondary: return new[] { ".........", "..#...#..", "..#...#..", ".###.###.", ".###.###.", "..#...#..", "..#...#..", ".........", "........." };
                case BattleHudData.WeaponBeam: return new[] { ".....#...", "....#....", "...#.....", "..#......", ".#####...", "......#..", ".....#...", "....#....", "...#....." };
                default: return new[] { "....#....", "...###...", "..#####..", ".#######.", "#########", ".#######.", "..#####..", "...###...", "....#...." };
            }
        }

        public void Dispose()
        {
            foreach (var texture in _generated) UnityEngine.Object.Destroy(texture);
            _generated.Clear();
            _grayCache.Clear();
            _placeholders.Clear();
        }
    }
}
