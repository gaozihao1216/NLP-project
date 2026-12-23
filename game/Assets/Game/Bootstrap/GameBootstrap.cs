// 唯一知道所有具体实现的地方。业务模块之间互不知晓。
// 换假实现为真实现，只改这里，不碰 Application 和各模块。

using System;
using System.IO;
using System.Linq;
using StarPawn.Application;
using StarPawn.Combat.Content;
using StarPawn.Combat.Contracts;
using StarPawn.Combat.Domain;
using StarPawn.Economy.Domain;
using StarPawn.Fleet.Domain;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using StarPawn.Infrastructure;
using StarPawn.Narrative.Contracts;
using StarPawn.Narrative.Domain;
using StarPawn.Navigation.Contracts;
using StarPawn.Navigation.Domain;
using StarPawn.Officer.Domain;
using StarPawn.Progression.Domain;
using StarPawn.Relations.Domain;

namespace StarPawn.Bootstrap
{
    public static class GameBootstrap
    {
        /// <summary>
        /// 内容根目录。Unity 里用 Application.streamingAssetsPath 之类传入；
        /// 独立运行时可传 content/ 的实际路径。
        /// <para>
        /// 传了路径就表示「配置必须生效」：读不到、读错、一个舰都没解析出来都会抛
        /// <see cref="InvalidOperationException"/>，不会悄悄退回内置数值。
        /// 不传路径才走内置镜像，那是显式选择（编辑器里还没有内容、纯演示）。
        /// </para>
        /// </summary>
        public static CampaignFacade Create(bool highCommandCoversSupply = true, string contentRoot = null, bool demoSquads = false,
            int escortCount = 5, string scenarioId = null, bool useStoryFlow = false)
        {
            if (!string.IsNullOrEmpty(scenarioId) && string.IsNullOrEmpty(contentRoot))
                throw new InvalidOperationException(
                    "指定 scenarioId='" + scenarioId + "' 时必须同时提供 contentRoot，否则关卡配置无处读取。");
            var ships = ResolveShips(contentRoot);
            var skills = ResolveSkillUnits(contentRoot, ships);
            var countermeasures = ResolveCountermeasures(contentRoot);
            var scenario = scenarioId == null ? null : BattleScenarioLoader.Load(contentRoot, scenarioId, ships, skills, countermeasures);
            if (scenario != null) UnityEngine.Debug.Log("[BattleDemo] " + BattleScenarioLoader.Describe(scenario));

            INarrativeRuntime narrative = new FakeNarrativeRuntime();
            // 沙盒也需要星图数据生成目标星系的三维远景。是否进入剧情由启动器单独决定。
            IStarMapDefinitionSource starMaps = scenario != null
                ? new JsonStarMapSource(contentRoot) : null;
            if (useStoryFlow)
            {
                if (string.IsNullOrEmpty(contentRoot))
                    throw new InvalidOperationException("剧情星图流程需要 contentRoot，否则无法读取章节与星图。");
                narrative = new DataDrivenNarrativeRuntime(new JsonStoryDefinitionSource(contentRoot).Get());
                starMaps = new JsonStarMapSource(contentRoot);
            }

            var services = new GameServices
            {
                Navigation = new FakeNavigationService(new EntityId("sys.kaila")),
                Fleet = scenario == null ? new FakeFleetService(demoSquads, escortCount) :
                    new FakeFleetService(scenario.Allies.Select(e => new OwnedShipState
                    {
                        ShipId = e.ShipId, DefinitionId = e.DefinitionId, Name = e.DefinitionId.ToString(),
                        SquadIndex = e.SquadIndex, AssignedRole = (StarPawn.Fleet.Contracts.SquadRole)e.Role,
                        IsInFleet = true, HullIntegrity01 = e.InheritedHull01, Readiness = ShipReadiness.Ready
                    })),
                Economy = new FakeEconomyService(highCommandCoversSupply),
                Progression = new FakeProgressionService(),
                Relations = new FakeRelationsService(),
                Narrative = narrative,
                Combat = new CombatRuntime(),
                DemoScenario = scenario,
                Ships = ships,
                SkillUnits = skills,
                Countermeasures = countermeasures,
                Advisor = new RuleBasedOfficer(),
                TacticalHints = new RuleBasedOfficer() as StarPawn.Officer.Contracts.ITacticalHintProvider,
                Rewards = string.IsNullOrEmpty(contentRoot) ? null : new JsonMissionRewardSource(contentRoot),
                StarMaps = starMaps,
                Battlefields = string.IsNullOrEmpty(contentRoot) ? null : new JsonBattlefieldSource(contentRoot),
                Scenarios = string.IsNullOrEmpty(contentRoot) ? null :
                    new BattleScenarioCatalog(contentRoot, ships, skills, countermeasures),
                EquipmentUpgrades = new FakeEquipmentUpgradeService(
                    string.IsNullOrEmpty(contentRoot)
                        ? new BuiltinEquipmentUpgradeSource().Get()
                        : new JsonEquipmentUpgradeSource(contentRoot).Get()),
                SkillTree = new FakeSkillTreeService(
                    string.IsNullOrEmpty(contentRoot)
                        ? new BuiltinSkillTreeSource().Get()
                        : new JsonSkillTreeSource(contentRoot).Get()),
                Shop = new FakeShopService(
                    string.IsNullOrEmpty(contentRoot)
                        ? new BuiltinShopSource().Get()
                        : new JsonShopSource(contentRoot).Get()),
                Collection = new FakeCollectionService()
            };
            return new CampaignFacade(services);
        }

        /// <summary>
        /// 舰体配置源。
        ///
        /// 分成两种截然不同的情形，不要混：
        ///   · 没给 contentRoot —— 这是「明确选择不读配置」，用内置镜像，不算兜底；
        ///   · 给了 contentRoot —— 那就必须读到、且必须全对，任何错误直接抛。
        ///
        /// 旧实现把加载错误 `out _` 丢掉，全部失败时悄悄退回内置表：调参者改了 JSON、
        /// 战斗里却还是旧数值，而且没有任何一处会说「你的配置没生效」。这比崩溃难查得多。
        /// 内置表只服务于显式不传路径的测试与演示，不作为「路径给了但读坏了」的退路。
        /// </summary>
        private static IShipStatsSource ResolveShips(string contentRoot)
        {
            if (string.IsNullOrEmpty(contentRoot)) return ShipCatalog.Builtin;

            string shipsDir = Path.Combine(contentRoot, "ships");
            string[] errors;
            var catalog = ShipCatalog.LoadDirectory(shipsDir, out errors);

            if (errors.Length > 0)
                throw new InvalidOperationException(
                    "舰体配置读取失败（" + shipsDir + "）：\n  " + string.Join("\n  ", errors));

            if (catalog.Count == 0)
                throw new InvalidOperationException("舰体配置目录里没有任何可用舰体：" + shipsDir);

            return catalog;
        }

        /// <summary>
        /// 技能单位配置源。与舰体配置一样：给了 contentRoot 就必须读对，不静默退回内置值。
        /// </summary>
        private static ISkillUnitSource ResolveSkillUnits(string contentRoot, IShipStatsSource ships)
        {
            if (string.IsNullOrEmpty(contentRoot)) return SkillUnitCatalog.Builtin(ships);

            string dir = Path.Combine(contentRoot, "skill_units");
            string[] errors;
            var catalog = SkillUnitCatalog.LoadDirectory(dir, ships, out errors);
            if (errors.Length > 0)
                throw new InvalidOperationException(
                    "技能单位配置读取失败（" + dir + "）：\n  " + string.Join("\n  ", errors));
            if (catalog.All.Length == 0)
                throw new InvalidOperationException("技能单位配置目录里没有任何可用定义：" + dir);
            return catalog;
        }

        /// <summary>
        /// 对抗措施配置源。给了 contentRoot 就必须读对，不静默回退内置镜像。
        /// </summary>
        private static ICountermeasureSource ResolveCountermeasures(string contentRoot)
        {
            if (string.IsNullOrEmpty(contentRoot)) return CountermeasureCatalog.Builtin;

            string dir = Path.Combine(contentRoot, "countermeasures");
            string[] errors;
            var catalog = CountermeasureCatalog.LoadDirectory(dir, out errors);
            if (errors.Length > 0)
                throw new InvalidOperationException(
                    "对抗措施配置读取失败（" + dir + "）：\n  " + string.Join("\n  ", errors));
            if (catalog.All.Length == 0)
                throw new InvalidOperationException("对抗措施配置目录里没有任何可用定义：" + dir);
            return catalog;
        }

        /// <summary>内容校验。返回空数组表示通过；调用方决定是报错还是只打日志。</summary>
        public static string[] ValidateContent(string contentRoot)
        {
            return new BasicContentValidator().Validate(contentRoot);
        }
    }
}
