// 舰体配置表：把 content/ships/*.json 解析成按定义 ID 索引的 ResolvedShipStats。
//
// 这是 T01b 的产出口：application 与 tools 都通过它取属性，代码里不再各留一份数值表。
// 唯一例外是 Builtin —— 内容目录不可达时的兜底（Unity 打包前的临时状态），
// 它是 JSON 的镜像而不是第二真源：改数值必须改 JSON，Builtin 只跟着同步。
//
// 用法：
//   var catalog = ShipCatalog.LoadDirectory("content/ships", out errors);
//   ResolvedShipStats stats;
//   if (!catalog.TryGet("ship.g_cruiser", out stats)) { ... }

using System;
using System.Collections.Generic;
using System.IO;
using StarPawn.Combat.Contracts;

namespace StarPawn.Combat.Content
{
    public sealed class ShipCatalog : IShipStatsSource
    {
        private readonly Dictionary<string, ResolvedShipStats> _byId;

        private ShipCatalog(Dictionary<string, ResolvedShipStats> byId)
        {
            _byId = byId ?? new Dictionary<string, ResolvedShipStats>();
        }

        public int Count => _byId.Count;

        public string[] Ids
        {
            get
            {
                var ids = new string[_byId.Count];
                _byId.Keys.CopyTo(ids, 0);
                Array.Sort(ids, StringComparer.Ordinal);
                return ids;
            }
        }

        public bool TryGet(string definitionId, out ResolvedShipStats stats)
        {
            stats = null;
            return !string.IsNullOrEmpty(definitionId) && _byId.TryGetValue(definitionId, out stats);
        }

        /// <summary>同 TryGet，但取不到直接抛出。装配期用它，免得把缺配置拖到战斗中途。</summary>
        public ResolvedShipStats Get(string definitionId)
        {
            ResolvedShipStats stats;
            if (!TryGet(definitionId, out stats))
                throw new InvalidOperationException("没有该舰船配置: " + (definitionId ?? "(null)"));
            return stats;
        }

        /// <summary>
        /// 读一个目录下的所有 *.json。坏文件不中断整批：解析错误累积到 errors，
        /// 其余舰船照常可用——这样一次运行就能看到所有配置问题，而不是改一个跑一次。
        /// </summary>
        public static ShipCatalog LoadDirectory(string shipsDir, out string[] errors)
        {
            var log = new List<string>();
            var map = new Dictionary<string, ResolvedShipStats>(StringComparer.Ordinal);

            if (string.IsNullOrEmpty(shipsDir) || !Directory.Exists(shipsDir))
            {
                errors = new[] { "舰船配置目录不存在: " + (shipsDir ?? "(null)") };
                return new ShipCatalog(map);
            }

            var files = Directory.GetFiles(shipsDir, "*.json");
            Array.Sort(files, StringComparer.Ordinal);
            foreach (var file in files)
            {
                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch (Exception ex)
                {
                    // 读不动（权限、被占用）与格式错分开报，否则会去查 JSON 语法。
                    log.Add(Path.GetFileName(file) + ": 读取失败 " + ex.Message);
                    continue;
                }
                AddOne(text, Path.GetFileName(file), map, log);
            }

            errors = log.ToArray();
            return new ShipCatalog(map);
        }

        /// <summary>从内存里的 JSON 文本构造。测试与工具用，不碰文件系统。</summary>
        public static ShipCatalog FromJson(IEnumerable<string> jsonDocs, out string[] errors)
        {
            var log = new List<string>();
            var map = new Dictionary<string, ResolvedShipStats>(StringComparer.Ordinal);
            int i = 0;
            foreach (var json in jsonDocs) AddOne(json, "doc#" + (i++), map, log);
            errors = log.ToArray();
            return new ShipCatalog(map);
        }

        private static void AddOne(string json, string source,
            Dictionary<string, ResolvedShipStats> map, List<string> log)
        {
            string id;
            ResolvedShipStats stats;
            string[] errors;
            if (!ShipConfigParser.TryParse(json, out id, out stats, out errors))
            {
                foreach (var e in errors) log.Add(source + ": " + e);
                return;
            }

            if (map.ContainsKey(id))
            {
                log.Add(source + ": 舰船 ID 重复 (" + id + ")");
                return;
            }
            map[id] = stats;
        }

        private static ShipCatalog _builtin;

        /// <summary>
        /// 内容目录不可达时的兜底。**数值必须与 content/ships/*.json 一致**，
        /// 它只是让「没有 Unity 内容目录」的环境（契约测试、空 contentRoot 的 Bootstrap）能跑。
        /// 完整加载器接入后，这个属性应当整体删除。
        /// 属性缓存一份：ResolvedShipStats 不可变，重复构造只是白费 GC。
        /// </summary>
        public static ShipCatalog Builtin => _builtin ?? (_builtin = BuildBuiltin());

        private static ShipCatalog BuildBuiltin()
        {
            var map = new Dictionary<string, ResolvedShipStats>(StringComparer.Ordinal)
            {
                ["ship.a_patrol"] = Make(
                    120f, 3.2f, 4.5f, 20f, 1800f, 660f, 3.2f, 0.85f, 0.6f,
                    new ManeuverProfile(0.4f, 4.5f, 2.7f, 8.1f, 18f, 10.8f, 32.4f),
                    new PowerProfile(80f, 4.2f, 4.8f, 0.5f, 1.25f, 0.2f),
                    new ShieldProfile(0.85f, 0.55f, 0.15f, 0.25f, 4f, 3f, 0.12f, 0.3f),
                    new OverloadProfile(32f, 1.5f, 80f, 6f),
                    new[]
                    {
                        Turret("bow", 0f, 0.09f, 0.45f, 0f, 135f, 3.2f, 10f, 660f, 1800f),
                        Turret("stern", 0f, 0.06f, -0.45f, 180f, 135f, 3.2f, 10f, 660f, 1800f)
                    },
                    new DetectionProfile(1.4f, 0.9f, 1.6f, 0.35f, 0.25f, 0.45f, 900f, 350f, 2500f)),
                ["ship.d_destroyer"] = Make(
                    300f, 2.8f, 3.2f, 40f, 2400f, 780f, 4.5f, 0.88f, 0.81f,
                    new ManeuverProfile(0.35f, 3.2f, 1.9f, 5.8f, 12.8f, 7.6f, 23f),
                    new PowerProfile(140f, 3.6f, 4.4f, 0.7f, 1.5f, 0.2f),
                    new ShieldProfile(0.85f, 0.55f, 0.15f, 0.25f, 4f, 5f, 0.12f, 0.3f),
                    new OverloadProfile(64f, 1.5f, 160f, 6f),
                    new[]
                    {
                        Turret("bow.l", 0.27f, 0.12f, 0.6f, 0f, 130f, 4.5f, 13f, 780f, 2400f),
                        new TurretProfile("bow.r", -0.27f, 0.12f, 0.6f, 0f, 100f, -10f, 75f,
                            3f, 16f, 0f, 450f, DamageChannel.Beam, WeaponKind.Beam, chargeSeconds: 1.5f,
                            mountPort: TurretMountPort.Bow),
                        Turret("stern", 0f, 0.09f, -0.6f, 180f, 130f, 4.5f, 13f, 780f, 2400f)
                    },
                    new DetectionProfile(1f, 0.85f, 1.2f, 0.4f, 0.3f, 0.6f, 900f, 350f, 2500f)),
                ["ship.g_cruiser"] = Make(
                    800f, 2f, 2f, 100f, 3200f, 900f, 6f, 0.92f, 1.11f,
                    new ManeuverProfile(0.25f, 2f, 1.2f, 3.6f, 8f, 4.8f, 14.4f),
                    new PowerProfile(120f, 3.2f, 4.4f, 0.9f, 1.75f, 0.18f),
                    new ShieldProfile(0.85f, 0.55f, 0.15f, 0.25f, 4f, 8f, 0.12f, 0.3f),
                    new OverloadProfile(120f, 1.5f, 300f, 6f),
                    new[]
                    {
                        Turret("bow.l", 0.39f, 0.15f, 0.81f, 0f, 140f, 6f, 25f, 900f, 3200f),
                        Turret("bow.r", -0.39f, 0.15f, 0.81f, 0f, 140f, 6f, 25f, 900f, 3200f),
                        Turret("stern.l", 0.33f, 0.09f, -0.81f, 180f, 140f, 6f, 25f, 900f, 3200f),
                        Turret("stern.r", -0.33f, 0.09f, -0.81f, 180f, 140f, 6f, 25f, 900f, 3200f)
                    },
                    new DetectionProfile(1.1f, 0.7f, 1.4f, 0.45f, 0.35f, 0.75f, 900f, 350f, 2500f)),
                ["ship.u_patrol_craft"] = Make(
                    90f, 5.5f, 8f, 0f, 1400f, 700f, 3f, 0.6f, 0.45f,
                    new ManeuverProfile(0.9f, 8f, 5f, 12f, 32f, 20f, 48f),
                    new PowerProfile(80f, 4f, 0f, 0f, 0f, 0.2f),
                    new ShieldProfile(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.3f),
                    new OverloadProfile(20f, 1.5f, 20f, 6f),
                    new TurretProfile[0],
                    new DetectionProfile(1.6f, 0.7f, 1.8f, 0.25f, 0.2f, 0.35f, 1200f, 300f, 3000f),
                    shieldRadiusKm: 0.45f, unarmed: true, armor: new ArmorProfile(0.2f, 0.3f)),
                ["ship.u_wingman"] = Make(
                    120f, 7.5f, 14f, 10f, 1800f, 800f, 2.2f, 0.9f, 0.4f,
                    new ManeuverProfile(1.4f, 14f, 10f, 20f, 56f, 40f, 80f),
                    new PowerProfile(100f, 4f, 0f, 0f, 0.6f, 0.2f),
                    new ShieldProfile(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.3f),
                    new OverloadProfile(22f, 1.5f, 22f, 6f),
                    new[]
                    {
                        Turret("bow", 0.12f, 0.04f, 0.32f, 0f, 120f, 2.2f, 10f, 800f, 1800f, WeaponKind.Secondary),
                        Turret("port", -0.12f, 0.04f, 0.18f, -45f, 120f, 2.2f, 10f, 800f, 1800f, WeaponKind.Secondary)
                    },
                    new DetectionProfile(1f, 1f, 1f, 0.45f, 0.5f, 0.55f, 900f, 350f, 2500f),
                    shieldRadiusKm: 0.4f, armor: new ArmorProfile(0.15f, 0.25f)),
                ["ship.u_guidance_wingman"] = Make(
                    120f, 7.5f, 14f, 10f, 1800f, 800f, 2.2f, 0.9f, 0.4f,
                    new ManeuverProfile(1.4f, 14f, 10f, 20f, 56f, 40f, 80f),
                    new PowerProfile(100f, 4f, 0f, 0f, 0.6f, 0.2f),
                    new ShieldProfile(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.3f),
                    new OverloadProfile(22f, 1.5f, 22f, 6f),
                    new[]
                    {
                        new TurretProfile("bow", 0f, 0.1f, 0.4f, 0f, 120f, -10f, 75f,
                            6f, 18f, 700f, 1800f, DamageChannel.Kinetic, WeaponKind.Missile, 0f,
                            TurretPlatform.GuidanceTurret, TurretMountPort.Bow, 0f, 150f)
                    },
                    new DetectionProfile(1f, 1f, 1f, 0.45f, 0.5f, 0.55f, 900f, 350f, 2500f),
                    shieldRadiusKm: 0.4f, armor: new ArmorProfile(0.15f, 0.25f)),
                ["ship.u_marker_wingman"] = Make(
                    120f, 7.5f, 14f, 10f, 1800f, 800f, 2.2f, 0.9f, 0.4f,
                    new ManeuverProfile(1.4f, 14f, 10f, 20f, 56f, 40f, 80f),
                    new PowerProfile(100f, 4f, 0f, 0f, 0.6f, 0.2f),
                    new ShieldProfile(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.3f),
                    new OverloadProfile(22f, 1.5f, 22f, 6f),
                    new[]
                    {
                        new TurretProfile("bow", 0f, 0.1f, 0.4f, 0f, 120f, -10f, 75f,
                            8f, 0f, 800f, 600f, DamageChannel.Kinetic, WeaponKind.HeatMarker, 0f,
                            TurretPlatform.HeatMarkerGun, TurretMountPort.Bow, 0f, 0f, 0.6f)
                    },
                    new DetectionProfile(1f, 1f, 1f, 0.45f, 0.5f, 0.55f, 900f, 350f, 2500f),
                    shieldRadiusKm: 0.4f, armor: new ArmorProfile(0.15f, 0.25f)),
            };
            return new ShipCatalog(map);
        }

        /// <summary>内置镜像里的炮座。俯仰取缺省 -10..75、通道取动能，与 JSON 的缺省规则一致。</summary>
        private static TurretProfile Turret(string id, float right, float up, float forward,
            float yawCenter, float yawHalf, float reload, float damage, float velocity, float range,
            WeaponKind kind = WeaponKind.Cannon)
        {
            // 安装口按 id 前缀推导，与 content/ships/*.json 的填写规则一致。
            TurretMountPort port = id.StartsWith("bow", StringComparison.Ordinal) ? TurretMountPort.Bow
                : id.StartsWith("stern", StringComparison.Ordinal) ? TurretMountPort.Stern
                : id.StartsWith("port", StringComparison.Ordinal) ? TurretMountPort.Port
                : id.StartsWith("starboard", StringComparison.Ordinal) ? TurretMountPort.Starboard
                : TurretMountPort.Unspecified;
            // 与 JSON 的 role 约定一致：舰首炮座为主炮、舰尾炮座为副炮，其余默认主炮。
            TurretRole role = id.StartsWith("stern", StringComparison.Ordinal)
                ? TurretRole.Secondary : TurretRole.Main;
            return new TurretProfile(id, right, up, forward, yawCenter, yawHalf, -10f, 75f,
                reload, damage, velocity, range, DamageChannel.Kinetic, kind, 0f, null, port,
                0f, 0f, 0f, role);
        }

        private static ResolvedShipStats Make(float hp, float maxSpeed, float turnRate,
            float gunDamage, float gunRange, float shellVelocity, float reload,
            float accuracy, float hullRadius, ManeuverProfile maneuver, PowerProfile power,
            ShieldProfile shield, OverloadProfile overload, TurretProfile[] turrets,
            DetectionProfile detection = null, float shieldRadiusKm = 1.8f, bool unarmed = false,
            ArmorProfile? armor = null)
            => new ResolvedShipStats(
                maxHull: hp, maxSpeedKps: maxSpeed, turnRateDps: turnRate,
                gunDamage: gunDamage, gunRangeKm: gunRange, shellVelocityKps: shellVelocity,
                reloadSeconds: reload,
                shieldCapacity: overload.BufferCapacity, shieldRegenPerSec: shield.RegenPerSec,
                accuracy01: accuracy, hullRadiusKm: hullRadius, maneuver: maneuver,
                maxSpreadDeg: ResolvedShipStats.DefaultMaxSpreadDeg, power: power,
                armor: armor ?? ArmorProfile.Default, shield: shield, overload: overload,
                turrets: turrets, shieldRadiusKm: shieldRadiusKm,
                detection: detection ?? DetectionProfile.Default,
                allowNoTurrets: unarmed);
    }
}
