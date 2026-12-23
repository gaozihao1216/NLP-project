// 应用层：按用户行为组织工作流，避免把所有逻辑塞进巨大的 GameManager。
// 只依赖各模块 Contracts，不引用任何 Domain 实现——具体实现由 Bootstrap 注入。

using System;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Economy.Contracts;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using StarPawn.Narrative.Contracts;
using StarPawn.Navigation.Contracts;
using StarPawn.Officer.Contracts;
using StarPawn.Progression.Contracts;
using StarPawn.Relations.Contracts;
using CombatSquadRole = StarPawn.Combat.Contracts.SquadRole;
using FleetSquadRole = StarPawn.Fleet.Contracts.SquadRole;
using FleetModel = StarPawn.Fleet.Contracts.Fleet;

namespace StarPawn.Application
{
    /// <summary>
    /// 战斗启动请求：表现层/任务配置传给门面的完整输入。
    /// 旧入口 LaunchBattle(EntityId[], ...) 等价于只填 EnemyShipIds/TargetSystemId 的默认请求。
    /// </summary>
    public sealed class BattleLaunchRequest
    {
        public EntityId[] EnemyShipIds = new EntityId[0];
        /// <summary>玩家战前从武器库选定的出战舰船；为空时沿用旧行为（自动带上可出战舰）。</summary>
        public EntityId[] AllyShipIds;
        /// <summary>每场战斗的己方最多携带舰船/武器数量；0 表示不启用上限。</summary>
        public int MaxAllyShips;
        /// <summary>每场战斗的己方最多携带主舰数量；0 表示不单独限制。</summary>
        public int MaxAllyFlagships;
        /// <summary>新路径：逐个敌舰指定舰型、编成、出生点、装备与血量等；非空时优先于 EnemyShipIds。</summary>
        public EnemyLaunchSpec[] Enemies;
        public EntityId? TargetSystemId;
        /// <summary>可选覆盖任务 ID；为空时使用 PrepareStoryBattle 设置的任务。</summary>
        public string MissionId;
        /// <summary>可选指定战斗关卡（scenario.*）；为空时使用剧情节点配置或旧默认战斗。</summary>
        public string ScenarioId;
        public BattleMode Mode = BattleMode.DestroyAll;
        public EntityId ObjectiveTargetId;
        public BattleRoute Route;
        public float TimeLimitSeconds = 300f;
        public BattleDifficultyProfile Difficulty = BattleDifficultyProfile.Default;
        /// <summary>沿用队友场景的战场尺度并缩为 1/4；填写时用请求覆盖。</summary>
        public string BattlefieldLayout = "asteroid_belt_01";
        /// <summary>可选：显式指定固定副本地图 ID；为空时按目标星系/当前任务解析。</summary>
        public string BattlefieldId;
        public Vec3 BattlefieldCenterKm = new Vec3(0f, 0f, 325f);
        public float BattlefieldRadiusKm = 875f;
        public int AsteroidCount = 40;
        public int RandomSeed = 20261122;
        public float FixedStep = 1f / 30f;
        /// <summary>旧路径或未显式给装备的敌舰使用的默认装备表。</summary>
        public EquipmentSpec[] EnemyEquipment;
        /// <summary>是否把旧的一击必杀测试开关应用到本次敌舰；正式数值默认关闭。</summary>
        public bool UseTestOneHitKill = false;
    }

    /// <summary>单艘敌舰的启动描述。留空字段沿用默认值：ship.a_patrol、自动编队位置与满血。</summary>
    public sealed class EnemyLaunchSpec
    {
        public EntityId ShipId;
        public string DefinitionId = "ship.a_patrol";
        public CombatSquadRole Role = CombatSquadRole.Escort;
        /// <summary>小于 0 时按列表下标取 0..3 轮流分配。</summary>
        public int SquadIndex = -1;
        public SpawnPoint? Spawn;
        public float MaxHull;
        public float MaxSpeedKps;
        public float InheritedHull01 = 1f;
        public EquipmentSpec[] Equipment;
    }

    /// <summary>各模块实例的集合。Bootstrap 负责装配，工作流只认接口。</summary>
    public sealed class GameServices
    {
        public INavigationService Navigation;
        public IFleetService Fleet;
        public IEconomyService Economy;
        public IProgressionService Progression;
        public IRelationsService Relations;
        public INarrativeRuntime Narrative;
        public ICombatRuntime Combat;
        public BattleStartSpec DemoScenario;
        /// <summary>
        /// 舰体配置源（content/ships 解析结果）。进战斗前由它解析属性，
        /// 应用层不认识 JSON，也不留第二份数值表。Bootstrap 装配，测试可注入内置表。
        /// </summary>
        public IShipStatsSource Ships;
        /// <summary>技能单位小队配置源。由 Bootstrap 装配，测试可注入内置表。</summary>
        public ISkillUnitSource SkillUnits;
        /// <summary>对抗措施配置源。由 Bootstrap 装配，测试可注入内置表。</summary>
        public ICountermeasureSource Countermeasures;
        public IStrategicAdvisor Advisor;
        public ITacticalHintProvider TacticalHints;
        /// <summary>任务奖励来源。为空时用代码里的安全默认值。</summary>
        public IMissionRewardSource Rewards;
        /// <summary>星图定义源。为空时表现层不显示星图，剧情面板照常工作。</summary>
        public IStarMapDefinitionSource StarMaps;
        /// <summary>固定副本地图快照源。按星图节点/任务的 battlefieldId 解析局部战场布局。</summary>
        public IBattlefieldSource Battlefields;
        /// <summary>战斗关卡模板源（content/battles）。为空时使用请求内联编成与默认地图。</summary>
        public IBattleScenarioSource Scenarios;
        /// <summary>装备升级状态，战斗启动时读取等级并打包进 BattleStartSpec。</summary>
        public IEquipmentUpgradeService EquipmentUpgrades;
        /// <summary>技能树状态；为空时按无增益处理。</summary>
        public ISkillTreeService SkillTree;
        /// <summary>商店状态；为空时商店不可用。</summary>
        public IShopService Shop;
        /// <summary>资源采集小游戏的次数与产出状态。</summary>
        public ICollectionService Collection;
    }

    /// <summary>应用层门面，供表现层调用。表现层不接触任何 Domain。</summary>
    public sealed class CampaignFacade
    {
        private readonly GameServices _s;
        private readonly HashSet<EntityId> _settledBattleIds = new HashSet<EntityId>();
        private readonly List<BattleSummary> _submittedBattles = new List<BattleSummary>();
        private EntityId _activeBattleId;
        private string _activeMissionId = "mission.first_contact";
        /// <summary>测试期开关：true 时敌舰最大结构压到 1 点，方便一击必沉；正式数值使用 false。</summary>
        public const bool EnemyOneHitKillForTesting = false;
        private const float EnemyOneHitTestHull = 1f;
        /// <summary>战舰维修定价：每修复 1 点舰体上限消耗 0.05 合金（向上取整，最低 1）。</summary>
        private const float RepairAlloyPerHullPoint = 0.05f;
        /// <summary>完整度达到该值视为满血，不再收费维修。</summary>
        private const float RepairFullThreshold = 0.999f;
        /// <summary>每场战斗默认己方最多携带舰船与主舰数；内容关卡可在 BattleStartSpec 覆盖。</summary>
        public const int DefaultMaxAllyShips = 6;
        public const int DefaultMaxAllyFlagships = 2;
        /// <summary>
        /// 开战时捕获的结算元数据。结算只认这份不可变快照，
        /// 不读可被表现层改写的 BattleStartSpec——防止改 spec 发错奖励/主张错星系。
        /// </summary>
        private string _settlementMissionId;
        private EntityId _settlementTargetSystemId;
        /// <summary>最近一次接取的星图任务目标与固定副本地图；进入战斗时沿用，保证局部地图与星图节点一致。</summary>
        private EntityId _activeStarMapSystemId;
        private string _activeBattlefieldId;
        /// <summary>当前剧情战斗节点指定的战斗关卡；下一个 PrepareStoryBattle 会覆盖。</summary>
        private string _activeScenarioId;
        private readonly EntityId _playerFlagshipId = new EntityId("ship.flag.001");
        /// <summary>战斗期舰队副本：击沉事件在这里产生换位计划，不污染持久舰队状态。</summary>
        private FleetModel _battleFleet;
        private readonly List<EscortReassignment> _pendingReassignments = new List<EscortReassignment>();

        public CampaignFacade(GameServices services) { _s = services; }

        /// <summary>开战时把结算所需字段从 spec 复制到不可变快照，之后 spec 被改写也不影响结算。</summary>
        private void CaptureSettlementMeta(BattleStartSpec spec)
        {
            if (spec == null) return;
            _settlementMissionId = spec.MissionId;
            _settlementTargetSystemId = spec.TargetSystemId;
        }

        public BattleStartSpec LaunchDemoBattle()
        {
            var spec = _s.DemoScenario;
            if (spec == null)
                return LaunchBattle(new[] { new EntityId("enemy.0"), new EntityId("enemy.1"), new EntityId("enemy.2") });

            var system = spec.TargetSystemId.IsEmpty ? _s.Navigation.Read().CurrentSystemId : spec.TargetSystemId;
            spec = spec.ForSession(new EntityId("battle." + Guid.NewGuid().ToString("N")), system);
            var targetNode = FindStarMapNode(system);
            if (system != _s.DemoScenario.TargetSystemId)
            {
                spec.Starlight01 = targetNode?.Starlight01 ?? BattleRules.DefaultStarlight01;
            }
            if (targetNode != null)
                spec.BindStarField(targetNode.PrimaryStar, StellarDistribution.ForBattle(_s.StarMaps.Get(), system.ToString()));
            _s.Combat.Initialize(spec);
            _activeBattleId = spec.BattleId;
            _activeMissionId = spec.MissionId;
            CaptureSettlementMeta(spec);
            _battleFleet = _s.Fleet.Read().Fleet?.Clone();
            _pendingReassignments.Clear();
            return spec;
        }

        public CommandResult StartCampaign()
        {
            if (_s.Narrative == null) return CommandResult.Fail("NO_NARRATIVE", "剧情模块未装配");
            _activeStarMapSystemId = default(EntityId);
            _activeBattlefieldId = null;
            _activeScenarioId = null;
            NarrativeUpdate update;
            return _s.Narrative.Evaluate(BuildFacts(), out update);
        }

        /// <summary>
        /// 战斗节点的任务 ID 由剧情决定。表现层先调用它，再 LaunchBattle；
        /// 不能由战斗层反查剧情，也不让表现层自己改任务状态。
        /// 队友的关卡演示若已用 scenario 指定 MissionId，本方法不参与。
        /// </summary>
        public CommandResult PrepareStoryBattle()
        {
            var view = ReadStory();
            if (view == null || view.Battle == null || string.IsNullOrEmpty(view.Battle.MissionId))
                return CommandResult.Fail("NO_STORY_BATTLE", "当前剧情节点不是战斗节点");
            _activeMissionId = view.Battle.MissionId;
            _activeScenarioId = view.Battle.ScenarioId;
            return CommandResult.Ok();
        }

        // 两个模块各自保留 SquadRole，应用层显式映射，业务边界清楚。
        private static CombatSquadRole ToCombatRole(FleetSquadRole role)
        {
            switch (role)
            {
                case FleetSquadRole.Flagship: return CombatSquadRole.Flagship;
                case FleetSquadRole.Escort: return CombatSquadRole.Escort;
                case FleetSquadRole.Scout: return CombatSquadRole.Scout;
                case FleetSquadRole.Carrier: return CombatSquadRole.Carrier;
                default: return CombatSquadRole.Escort;
            }
        }

        private bool _inAtomic;

        /// <summary>门面自己的记账也要进检查点，否则回滚只还原服务、不还原记账。</summary>
        private sealed class FacadeCheckpoint
        {
            public HashSet<EntityId> Settled;
            public List<BattleSummary> Submitted;
            public EntityId ActiveBattleId;
            public string ActiveMissionId;
        }

        private FacadeCheckpoint CaptureFacade()
        {
            return new FacadeCheckpoint
            {
                Settled = new HashSet<EntityId>(_settledBattleIds),
                Submitted = new List<BattleSummary>(_submittedBattles),
                ActiveBattleId = _activeBattleId,
                ActiveMissionId = _activeMissionId
            };
        }

        private static void AddCheckpoint(List<KeyValuePair<IStateCheckpoint, object>> list, object service)
        {
            var cp = service as IStateCheckpoint;
            if (cp != null) list.Add(new KeyValuePair<IStateCheckpoint, object>(cp, cp.CaptureState()));
        }

        private List<KeyValuePair<IStateCheckpoint, object>> CaptureServices()
        {
            var list = new List<KeyValuePair<IStateCheckpoint, object>>();
            AddCheckpoint(list, _s.Navigation);
            AddCheckpoint(list, _s.Fleet);
            AddCheckpoint(list, _s.Economy);
            AddCheckpoint(list, _s.Progression);
            AddCheckpoint(list, _s.Relations);
            AddCheckpoint(list, _s.Narrative);
            AddCheckpoint(list, _s.EquipmentUpgrades);
            AddCheckpoint(list, _s.SkillTree);
            AddCheckpoint(list, _s.Shop);
            AddCheckpoint(list, _s.Collection);
            return list;
        }

        /// <summary>
        /// 跨模块原子事务。单机同步执行：先给所有可回滚服务与门面打检查点，
        /// 任一步失败就全量还原，失败不留半份状态。
        /// 嵌套调用由最外层统一回滚，内层直接执行，避免重复检查点互相覆盖。
        /// </summary>
        private CommandResult Atomic(Func<CommandResult> work)
        {
            if (_inAtomic) return work();
            _inAtomic = true;
            try
            {
                var checkpoints = CaptureServices();
                var facade = CaptureFacade();
                var result = work();
                if (result.Success) return result;

                for (int i = checkpoints.Count - 1; i >= 0; i--)
                    checkpoints[i].Key.RestoreState(checkpoints[i].Value);
                _settledBattleIds.Clear();
                foreach (var id in facade.Settled) _settledBattleIds.Add(id);
                _submittedBattles.Clear();
                _submittedBattles.AddRange(facade.Submitted);
                _activeBattleId = facade.ActiveBattleId;
                _activeMissionId = facade.ActiveMissionId;
                return result;
            }
            finally { _inAtomic = false; }
        }

        public CommandResult TravelToSystem(EntityId destination)
        {
            // 补给与移动在同一事务里：移动失败就把扣的补给退回去。
            return Atomic(() =>
            {
                bool paidByHighCommand;
                var supply = _s.Economy.SettleSupply(20, out paidByHighCommand);
                if (!supply.Success) return supply;
                return _s.Navigation.TravelTo(destination);
            });
        }

        /// <summary>兼容旧入口：按队友版战场尺度启动 DestroyAll / Normal 战斗。</summary>
        public BattleStartSpec LaunchBattle(EntityId[] enemyShipIds, EntityId? targetSystemId = null)
        {
            return LaunchBattle(new BattleLaunchRequest
            {
                EnemyShipIds = enemyShipIds,
                TargetSystemId = targetSystemId
            });
        }

        /// <summary>
        /// 完整战斗启动：出战舰按战备状态过滤并继承长期损伤；我方装备等级从升级服务读取，
        /// 敌舰按请求生成（含装备/血量），模式/航线/难度打包进 BattleStartSpec 交给战斗层。
        /// 队友版的技能单位、对抗措施与结算快照在此链路中保持原有语义。
        /// </summary>
        public BattleStartSpec LaunchBattle(BattleLaunchRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var enemyShipIds = request.EnemyShipIds ?? new EntityId[0];
            var scenario = ResolveScenario(request);
            var fleet = _s.Fleet.Read();
            var fleetModel = fleet.Fleet;
            _battleFleet = fleetModel == null ? null : fleetModel.Clone();
            _pendingReassignments.Clear();
            var currentSystem = _s.Navigation.Read().CurrentSystemId;
            EntityId targetSystem = request.TargetSystemId
                ?? (!_activeStarMapSystemId.IsEmpty ? _activeStarMapSystemId :
                    (scenario != null && !scenario.TargetSystemId.IsEmpty ? scenario.TargetSystemId : currentSystem));
            StarMapNodeDefinition targetNode = FindStarMapNode(targetSystem);
            BattlefieldLayoutDefinition sceneLayout = ResolveBattlefieldLayout(request, targetSystem, targetNode, scenario);
            var allies = new List<FleetEntry>();
            var escortCounts = new int[BattleRules.MaxSquads];
            var escortIndices = new int[BattleRules.MaxSquads];
            var chosen = new List<OwnedShipState>();
            HashSet<EntityId> selectedIds = request.AllyShipIds != null
                ? new HashSet<EntityId>(request.AllyShipIds) : null;
            int maxShips = request.MaxAllyShips;
            int maxFlagships = request.MaxAllyFlagships;
            foreach (var member in fleet.Ships)
            {
                if (member == null || !member.IsInFleet || !_s.Fleet.IsLaunchable(member.ShipId)) continue;
                if (member.AssignedRole != FleetSquadRole.Flagship && member.SquadIndex == FleetRules.EscortReserve) continue;
                if (member.SquadIndex < 0 || member.SquadIndex >= BattleRules.MaxSquads)
                    throw new InvalidOperationException("舰船分队编号越界：" + member.ShipId);
                if (selectedIds != null && !selectedIds.Contains(member.ShipId)) continue;
                chosen.Add(member);
            }
            // 护航舰必须跟随已选主舰：同一分队内没有主舰就不允许出航。
            var selectedFlagSquadSet = new HashSet<int>();
            foreach (var member in chosen)
                if (member.AssignedRole == FleetSquadRole.Flagship)
                    selectedFlagSquadSet.Add(member.SquadIndex);
            if (selectedIds != null)
            {
                foreach (var member in chosen)
                {
                    if (member.AssignedRole == FleetSquadRole.Flagship) continue;
                    if (selectedFlagSquadSet.Contains(member.SquadIndex)) continue;
                    throw new InvalidOperationException(
                        "选择护航舰前必须先选择所属主舰: " + member.ShipId + "（分队 " + (member.SquadIndex + 1) + "）");
                }
            }
            else
            {
                // 旧入口/未显式选舰：先剔除没有主舰的护航舰，再按携带上限自动补全。
                chosen.RemoveAll(m => m.AssignedRole != FleetSquadRole.Flagship &&
                    !selectedFlagSquadSet.Contains(m.SquadIndex));
                if (maxShips > 0 || maxFlagships > 0)
                {
                    var trimmed = new List<OwnedShipState>();
                    var pickedFlagSquads = new HashSet<int>();
                    int flagshipCount = 0;
                    // 先主舰后护航舰；护航舰只从已选主舰所属分队补充。
                    foreach (var member in chosen)
                    {
                        if (maxShips > 0 && trimmed.Count >= maxShips) break;
                        if (member.AssignedRole != FleetSquadRole.Flagship) continue;
                        if (maxFlagships > 0 && flagshipCount >= maxFlagships) continue;
                        trimmed.Add(member);
                        pickedFlagSquads.Add(member.SquadIndex);
                        flagshipCount++;
                    }
                    foreach (var member in chosen)
                    {
                        if (maxShips > 0 && trimmed.Count >= maxShips) break;
                        if (member.AssignedRole == FleetSquadRole.Flagship) continue;
                        if (!pickedFlagSquads.Contains(member.SquadIndex)) continue;
                        trimmed.Add(member);
                    }
                    chosen = trimmed;
                }
            }
            // 选中的主舰按分队顺序压缩成 0..x-1，数字键 1-x 正好对应本次出战的主舰，
            // 不会切到没有主舰的空白分队；护航舰跟随其所属主舰的新分队编号。
            // 没有可出击舰船时保持旧行为：生成空我方编成，由后续校验决定结果。
            var flagshipSquads = new List<int>();
            foreach (var member in chosen)
                if (member.AssignedRole == FleetSquadRole.Flagship && !flagshipSquads.Contains(member.SquadIndex))
                    flagshipSquads.Add(member.SquadIndex);
            flagshipSquads.Sort();
            var denseSquad = new Dictionary<int, int>();
            for (int i = 0; i < flagshipSquads.Count; i++) denseSquad[flagshipSquads[i]] = i;
            foreach (var member in chosen)
            {
                if (member.AssignedRole == FleetSquadRole.Flagship) continue;
                if (!denseSquad.ContainsKey(member.SquadIndex))
                    throw new InvalidOperationException("护航舰所属分队没有已选主舰: " + member.ShipId);
            }
            foreach (var member in chosen)
                if (member.AssignedRole != FleetSquadRole.Flagship)
                    escortCounts[denseSquad[member.SquadIndex]]++;

            var skillBonus = _s.SkillTree != null ? _s.SkillTree.ReadBonuses() : new SkillTreeBonus();
            bool convoySpawn = scenario != null && scenario.Objective != null &&
                scenario.Objective.Route != null && scenario.Objective.Route.Waypoints != null &&
                scenario.Objective.Route.Waypoints.Length >= 2;
            Vec3 convoyStart = default(Vec3);
            Vec3 convoyDir = Vec3.Forward, convoyRight = new Vec3(1f, 0f, 0f), convoyUp = Vec3.Up;
            float convoyYaw = 0f, convoyPitch = 0f;
            if (convoySpawn)
            {
                var route = scenario.Objective.Route;
                convoyStart = route.Waypoints[0];
                Vec3 delta = route.Waypoints[1] - convoyStart;
                convoyDir = delta.SqrLength > 1e-8f ? delta.Normalized : Vec3.Forward;
                Vec3 right = Vec3.Cross(Vec3.Up, convoyDir);
                if (right.SqrLength < 1e-8f) right = new Vec3(1f, 0f, 0f);
                convoyRight = right.Normalized;
                Vec3 up = Vec3.Cross(convoyDir, convoyRight);
                convoyUp = up.SqrLength > 1e-8f ? up.Normalized : Vec3.Up;
                convoyYaw = (float)Math.Atan2(convoyDir.X, convoyDir.Z) * 57.29578f;
                convoyPitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, convoyDir.Y))) * 57.29578f;
            }
            int playerSquadCount = flagshipSquads.Count;
            foreach (var ship in chosen)
            {
                int squadIndex = denseSquad[ship.SquadIndex];
                float lateral = (squadIndex % 2) * 300f - 150f;
                float forward = (squadIndex / 2) * 150f - 75f;
                float vertical = 0f;
                bool isEscort = ship.AssignedRole != FleetSquadRole.Flagship;
                if (convoySpawn)
                {
                    // 护航编队在运输舰起点后方展开，不挤占固定航线。
                    lateral = playerSquadCount <= 1 ? 0f : (squadIndex - (playerSquadCount - 1) * 0.5f) * 28f;
                    forward = -28f - squadIndex * 10f;
                }
                if (isEscort)
                {
                    FleetSlotOffset offset;
                    if (fleetModel != null && fleetModel.TryGetEscortOffset(ship.ShipId, out offset))
                    {
                        lateral += offset.X;
                        vertical += offset.Y;
                        forward += offset.Z;
                    }
                    else
                    {
                        double angle = 2.0 * Math.PI * escortIndices[squadIndex]++ /
                            Math.Max(1, escortCounts[squadIndex]);
                        lateral += (float)Math.Cos(angle) * 5f;
                        vertical = (float)Math.Sin(angle) * 5f;
                    }
                }
                SpawnPoint spawn;
                if (convoySpawn)
                {
                    Vec3 pos = convoyStart + convoyRight * lateral + convoyUp * vertical + convoyDir * forward;
                    spawn = new SpawnPoint(pos.X, pos.Y, pos.Z, convoyYaw, convoyPitch, 0f);
                }
                else
                {
                    spawn = new SpawnPoint(lateral, vertical, forward, 0f, 0f, 0f);
                }
                var upgradeRows = ReadUpgradeLevels(ship);
                float cooldownMultiplier;
                var upgradedStats = ApplyAllyUpgrades(ResolveStats(ship), upgradeRows, skillBonus,
                    isEscort, out cooldownMultiplier);
                allies.Add(new FleetEntry
                {
                    ShipId = ship.ShipId, DefinitionId = ship.DefinitionId,
                    Role = ToCombatRole(ship.AssignedRole),
                    SquadIndex = squadIndex,
                    Spawn = spawn,
                    // 护航舰自动开火是舰队级开关：所有分队的护航舰统一读取，不能只认 0 号分队的护航编组。
                    AutoFire = isEscort && (fleetModel == null || fleetModel.EscortAutoFireEnabled ||
                        fleetModel.ShouldEscortAutoFire(ship.ShipId)),
                    Stats = upgradedStats,
                    Equipment = ReadAllyEquipment(upgradeRows),
                    SkillCooldownMultiplier = cooldownMultiplier,
                    InheritedHull01 = ship.HullIntegrity01
                });
            }
            if (scenario != null)
            {
                foreach (var fixedAlly in scenario.Allies ?? new FleetEntry[0])
                    if (fixedAlly != null && (fixedAlly.IsTransport || fixedAlly.FollowRoute))
                        allies.Add(CloneFleetEntry(fixedAlly));
            }
            var enemies = new List<FleetEntry>();
            if (scenario != null)
            {
                foreach (var enemy in scenario.Enemies ?? new FleetEntry[0])
                    if (enemy != null) enemies.Add(CloneFleetEntry(enemy));
            }
            else if (request.Enemies != null && request.Enemies.Length > 0)
            {
                for (int j = 0; j < request.Enemies.Length; j++)
                {
                    var e = request.Enemies[j];
                    if (e == null) throw new InvalidOperationException("敌舰启动描述为空: " + j);
                    string definitionId = string.IsNullOrEmpty(e.DefinitionId) ? "ship.a_patrol" : e.DefinitionId;
                    var baseStats = StatsFor(definitionId);
                    if (request.UseTestOneHitKill && !(e.MaxHull > 0f)) baseStats = EnemyTestStats(baseStats);
                    var stats = ApplyEnemyOverrides(baseStats, e, definitionId);
                    SpawnPoint spawn = e.Spawn.HasValue
                        ? e.Spawn.Value
                        : new SpawnPoint(-150f + j * 150f, 0f, 650f, 180f, 0f, 0f);
                    var equipment = e.Equipment != null && e.Equipment.Length > 0
                        ? CloneEquipment(e.Equipment)
                        : CloneEquipment(request.EnemyEquipment);
                    enemies.Add(new FleetEntry
                    {
                        ShipId = e.ShipId,
                        DefinitionId = new ContentId(definitionId),
                        Role = e.Role,
                        SquadIndex = e.SquadIndex >= 0 ? e.SquadIndex : j % BattleRules.MaxSquads,
                        Spawn = spawn,
                        Stats = stats,
                        Equipment = equipment,
                        InheritedHull01 = e.InheritedHull01
                    });
                }
            }
            else
            {
                for (int j = 0; j < enemyShipIds.Length; j++)
                {
                    var stats = StatsFor("ship.a_patrol");
                    if (request.UseTestOneHitKill) stats = EnemyTestStats(stats);
                    enemies.Add(new FleetEntry
                    {
                        ShipId = enemyShipIds[j], DefinitionId = new ContentId("ship.a_patrol"),
                        Role = CombatSquadRole.Flagship,
                        SquadIndex = j % BattleRules.MaxSquads,
                        Spawn = new SpawnPoint(-150f + j * 150f, 0f, 650f, 180f, 0f, 0f),
                        Stats = stats,
                        Equipment = CloneEquipment(request.EnemyEquipment),
                        InheritedHull01 = 1f
                    });
                }
            }

            BattleMode mode = request.Mode == BattleMode.Unspecified ? BattleMode.DestroyAll : request.Mode;
            BattleObjective objective;
            if (scenario != null && scenario.Objective != null)
            {
                objective = CloneObjective(scenario.Objective);
                mode = BattleContractRules.ResolveMode(objective);
            }
            else
            {
                objective = new BattleObjective
                {
                    Kind = BattleContractRules.ModeToKind(mode),
                    Mode = mode,
                    TargetId = request.ObjectiveTargetId,
                    TimeLimitSeconds = request.TimeLimitSeconds,
                    Route = CloneRoute(request.Route)
                };
            }
            int maxAllyShips = request.MaxAllyShips > 0
                ? request.MaxAllyShips : (scenario != null ? scenario.MaxAllyShips : 0);
            int maxAllyFlagships = request.MaxAllyFlagships > 0
                ? request.MaxAllyFlagships : (scenario != null ? scenario.MaxAllyFlagships : 0);
            string missionId = !string.IsNullOrEmpty(request.MissionId) ? request.MissionId
                : (!string.IsNullOrEmpty(scenario?.MissionId) ? scenario.MissionId : _activeMissionId);
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle." + Guid.NewGuid().ToString("N").Substring(0, 8)),
                ScenarioId = scenario != null ? scenario.ScenarioId : request.ScenarioId,
                Title = scenario != null ? scenario.Title : null,
                MissionId = missionId,
                ScanAtStart = scenario != null && scenario.ScanAtStart,
                OriginSystemId = currentSystem,
                TargetSystemId = targetSystem,
                Starlight01 = targetNode != null ? targetNode.Starlight01
                    : (scenario != null ? scenario.Starlight01 : BattleRules.DefaultStarlight01),
                Allies = allies.ToArray(), Enemies = enemies.ToArray(),
                BattlefieldLayout = sceneLayout != null ? sceneLayout.Id
                    : (scenario != null ? scenario.BattlefieldLayout : request.BattlefieldLayout),
                BattlefieldCenterKm = sceneLayout != null ? sceneLayout.CenterKm
                    : (scenario != null ? scenario.BattlefieldCenterKm : request.BattlefieldCenterKm),
                BattlefieldRadiusKm = sceneLayout != null ? sceneLayout.RadiusKm
                    : (scenario != null ? scenario.BattlefieldRadiusKm : request.BattlefieldRadiusKm),
                AsteroidCount = sceneLayout != null
                    ? (sceneLayout.Obstacles != null ? sceneLayout.Obstacles.Length : 0)
                    : (scenario != null
                        ? (scenario.Obstacles != null ? scenario.Obstacles.Length : 0)
                        : request.AsteroidCount),
                Obstacles = sceneLayout != null ? CloneObstacles(sceneLayout.Obstacles)
                    : (scenario != null ? CloneObstacles(scenario.Obstacles) : null),
                Waypoints = sceneLayout != null ? CloneWaypoints(sceneLayout.Waypoints)
                    : (scenario != null ? CloneWaypoints(scenario.Waypoints) : null),
                SkillUnits = _s.SkillUnits != null ? _s.SkillUnits.All : null,
                Countermeasures = _s.Countermeasures != null ? _s.Countermeasures.All : null,
                EnemyReinforcement = CloneReinforcement(scenario != null ? scenario.EnemyReinforcement : null),
                Objective = objective,
                Difficulty = scenario != null ? CloneDifficulty(scenario.Difficulty)
                    : CloneDifficulty(request.Difficulty),
                MaxAllyShips = maxAllyShips,
                MaxAllyFlagships = maxAllyFlagships,
                RandomSeed = scenario != null ? scenario.RandomSeed : request.RandomSeed,
                FixedStep = scenario != null && scenario.FixedStep > 0f ? scenario.FixedStep : request.FixedStep
            };
            spec.BindStarField(targetNode?.PrimaryStar, StellarDistribution.ForBattle(_s.StarMaps?.Get(), targetSystem.ToString()));
            var check = BattleRules.ValidateSpec(spec);
            if (!check.Success) throw new InvalidOperationException("生成了非法战斗输入: " + check.Error);
            _activeBattleId = spec.BattleId;
            CaptureSettlementMeta(spec);
            _s.Combat.Initialize(spec);
            return spec;
        }

        /// <summary>读取该舰的升级项：主舰读自身，护航舰读所属分队的护航舰组。</summary>
        private UpgradeLevelView[] ReadUpgradeLevels(OwnedShipState ship)
        {
            if (_s.EquipmentUpgrades == null || ship == null) return new UpgradeLevelView[0];
            var rows = _s.EquipmentUpgrades.ReadLevels(ship.ShipId, ship.AssignedRole, ship.SquadIndex);
            return rows ?? new UpgradeLevelView[0];
        }

        /// <summary>
        /// 把单舰升级等级与全舰队技能树增益换算成战斗属性。
        /// 全部字段都在战斗层真实消费：血量、速度、炮伤、装填、射程、精度、装甲/护盾减伤与技能冷却。
        /// </summary>
        private static ResolvedShipStats ApplyAllyUpgrades(ResolvedShipStats stats,
            UpgradeLevelView[] rows, SkillTreeBonus bonus, bool isEscort,
            out float skillCooldownMultiplier)
        {
            skillCooldownMultiplier = 1f;
            if (stats == null) return stats;
            if (rows == null) rows = new UpgradeLevelView[0];
            if (bonus == null) bonus = new SkillTreeBonus();
            var roleBonus = bonus.ForRole(isEscort ? FleetSquadRole.Escort : FleetSquadRole.Flagship);

            float hullFactor = 1f, damageFactor = 1f, reloadFactor = 1f, rangeFactor = 1f, speedFactor = 1f;
            float accuracyAdd = 0f, armorAdd = 0f, shieldAdd = 0f, cooldownFactor = 1f;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (row == null || row.Level <= 0 || row.PercentPerLevel <= 0f) continue;
                float amount = row.Level * row.PercentPerLevel;
                string effect = string.IsNullOrEmpty(row.Effect) ? row.DimensionId : row.Effect;
                switch (effect)
                {
                    case "hull": hullFactor += amount; break;
                    case "damage": case "mainGun": damageFactor += amount; break;
                    case "reload": reloadFactor = Math.Max(0.2f, reloadFactor * (1f - amount)); break;
                    case "range": rangeFactor += amount; break;
                    case "accuracy": accuracyAdd += amount; break;
                    case "armor": armorAdd += amount; break;
                    case "shield": shieldAdd += amount; break;
                    case "speed": case "engine": speedFactor += amount; break;
                    case "cooldown": case "control": cooldownFactor = Math.Max(0.25f, cooldownFactor * (1f - amount)); break;
                }
            }

            hullFactor *= roleBonus.HullMultiplier;
            damageFactor *= roleBonus.DamageMultiplier;
            reloadFactor *= roleBonus.ReloadMultiplier;
            rangeFactor *= roleBonus.RangeMultiplier;
            speedFactor *= roleBonus.SpeedMultiplier;
            cooldownFactor *= roleBonus.CooldownMultiplier;
            accuracyAdd += roleBonus.AccuracyAdd;
            armorAdd += roleBonus.ArmorAdd;
            shieldAdd += roleBonus.ShieldAdd;
            skillCooldownMultiplier = Math.Max(0.25f, cooldownFactor);

            bool changed = Math.Abs(hullFactor - 1f) > 1e-6f ||
                Math.Abs(damageFactor - 1f) > 1e-6f ||
                Math.Abs(reloadFactor - 1f) > 1e-6f ||
                Math.Abs(rangeFactor - 1f) > 1e-6f ||
                Math.Abs(speedFactor - 1f) > 1e-6f ||
                Math.Abs(cooldownFactor - 1f) > 1e-6f ||
                Math.Abs(accuracyAdd) > 1e-6f ||
                Math.Abs(armorAdd) > 1e-6f ||
                Math.Abs(shieldAdd) > 1e-6f;
            if (!changed) return stats;

            var turrets = stats.Turrets ?? new TurretProfile[0];
            var scaledTurrets = new TurretProfile[turrets.Length];
            for (int i = 0; i < turrets.Length; i++)
            {
                var t = turrets[i];
                if (t == null) { scaledTurrets[i] = null; continue; }
                float roleDamageFactor = t.Role == TurretRole.Secondary
                    ? roleBonus.SecondaryDamageMultiplier : roleBonus.MainDamageMultiplier;
                scaledTurrets[i] = new TurretProfile(
                    t.Id, t.MountRightKm, t.MountUpKm, t.MountForwardKm,
                    t.YawCenterDeg, t.YawHalfArcDeg, t.PitchMinDeg, t.PitchMaxDeg,
                    Math.Max(0.1f, t.ReloadSeconds * reloadFactor),
                    t.Damage * damageFactor * roleDamageFactor,
                    t.ShellVelocityKps,
                    t.MaxRangeKm * rangeFactor,
                    t.Channel, t.Kind, t.ChargeSeconds, t.Platform, t.MountPort,
                    t.GuidedFlightKm, t.HomingRangeKm, t.HeatMarkStrength01, t.Role);
            }

            float armorBeam = Math.Min(0.95f, stats.Armor.BeamDr + armorAdd);
            float armorKinetic = Math.Min(0.95f, stats.Armor.KineticDr + armorAdd);
            float shieldFront = Math.Min(0.95f, stats.Shield.FrontDr + shieldAdd);
            float shieldSide = Math.Min(0.95f, stats.Shield.SideDr + shieldAdd);
            float shieldRear = Math.Min(0.95f, stats.Shield.RearDr + shieldAdd);

            return new ResolvedShipStats(
                stats.MaxHull * hullFactor,
                stats.MaxSpeedKps * speedFactor,
                stats.TurnRateDps,
                stats.GunDamage * damageFactor,
                stats.GunRangeKm * rangeFactor,
                stats.ShellVelocityKps,
                Math.Max(0.1f, stats.ReloadSeconds * reloadFactor),
                0f, 0f,
                Math.Max(0.05f, Math.Min(0.99f, stats.Accuracy01 + accuracyAdd)),
                stats.HullRadiusKm,
                stats.Maneuver,
                stats.MaxSpreadDeg,
                stats.Power,
                new ArmorProfile(armorBeam, armorKinetic),
                new ShieldProfile(shieldFront, shieldSide, shieldRear,
                    stats.Shield.TurnLossFactor, stats.Shield.RegenDelaySeconds, stats.Shield.RegenPerSec,
                    stats.Shield.DrainPerDamage, stats.Shield.RecoverFraction),
                stats.Overload,
                scaledTurrets,
                stats.ShieldRadiusKm,
                stats.Detection,
                allowNoTurrets: scaledTurrets.Length == 0);
        }

        /// <summary>读取升级项并转成战斗装备条目；升级服务未装配时给空表。</summary>
        private static EquipmentSpec[] ReadAllyEquipment(UpgradeLevelView[] rows)
        {
            if (rows == null || rows.Length == 0) return new EquipmentSpec[0];
            var result = new List<EquipmentSpec>();
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (row == null || string.IsNullOrEmpty(row.DimensionId)) continue;
                result.Add(new EquipmentSpec
                {
                    SlotId = row.DimensionId,
                    TypeId = row.DimensionId,
                    Level = row.Level,
                    PercentPerLevel = row.PercentPerLevel
                });
            }
            return result.ToArray();
        }

        private static ResolvedShipStats ApplyEnemyOverrides(ResolvedShipStats stats, EnemyLaunchSpec spec,
            string definitionId)
        {
            if (float.IsNaN(spec.MaxHull) || float.IsInfinity(spec.MaxHull) || spec.MaxHull < 0f)
                throw new InvalidOperationException("敌舰最大血量非法: " + definitionId + " = " + spec.MaxHull);
            if (float.IsNaN(spec.MaxSpeedKps) || float.IsInfinity(spec.MaxSpeedKps) || spec.MaxSpeedKps < 0f)
                throw new InvalidOperationException("敌舰最大速度非法: " + definitionId + " = " + spec.MaxSpeedKps);
            if (spec.MaxHull <= 0f && spec.MaxSpeedKps <= 0f) return stats;

            float hull = spec.MaxHull > 0f ? spec.MaxHull : stats.MaxHull;
            float speed = spec.MaxSpeedKps > 0f ? spec.MaxSpeedKps : stats.MaxSpeedKps;
            return new ResolvedShipStats(
                hull, speed, stats.TurnRateDps,
                stats.GunDamage, stats.GunRangeKm, stats.ShellVelocityKps, stats.ReloadSeconds,
                0f, 0f, stats.Accuracy01,
                stats.HullRadiusKm, stats.Maneuver, stats.MaxSpreadDeg,
                stats.Power, stats.Armor, stats.Shield, stats.Overload,
                stats.Turrets, stats.ShieldRadiusKm, stats.Detection,
                allowNoTurrets: stats.Turrets != null && stats.Turrets.Length == 0);
        }

        /// <summary>测试期：把敌舰最大结构压到极低，其余属性（含探测）保持原配置。</summary>
        private static ResolvedShipStats EnemyTestStats(ResolvedShipStats stats)
        {
            if (!EnemyOneHitKillForTesting || stats == null) return stats;
            return new ResolvedShipStats(
                EnemyOneHitTestHull, stats.MaxSpeedKps, stats.TurnRateDps,
                stats.GunDamage, stats.GunRangeKm, stats.ShellVelocityKps, stats.ReloadSeconds,
                0f, 0f, stats.Accuracy01,
                stats.HullRadiusKm, stats.Maneuver, stats.MaxSpreadDeg,
                stats.Power, stats.Armor, stats.Shield, stats.Overload,
                stats.Turrets, stats.ShieldRadiusKm, stats.Detection,
                allowNoTurrets: stats.Turrets != null && stats.Turrets.Length == 0);
        }

        private static EquipmentSpec[] CloneEquipment(EquipmentSpec[] source)
        {
            if (source == null || source.Length == 0) return new EquipmentSpec[0];
            var result = new EquipmentSpec[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                var item = source[i];
                if (item == null) { result[i] = null; continue; }
                result[i] = new EquipmentSpec
                {
                    SlotId = item.SlotId,
                    TypeId = string.IsNullOrEmpty(item.TypeId) ? item.SlotId : item.TypeId,
                    Level = item.Level,
                    PercentPerLevel = item.PercentPerLevel
                };
            }
            return result;
        }

        private StarMapNodeDefinition FindStarMapNode(EntityId systemId)
        {
            if (_s.StarMaps == null || systemId.IsEmpty) return null;
            var definition = _s.StarMaps.Get();
            if (definition == null || definition.Nodes == null) return null;
            string id = systemId.ToString();
            foreach (var node in definition.Nodes)
                if (node != null && string.Equals(node.SystemId, id, StringComparison.Ordinal)) return node;
            return null;
        }

        /// <summary>按「请求覆盖 → 当前星图任务的局部副本地图 → 目标星系节点上的固定地图」解析布局。</summary>
        private BattlefieldLayoutDefinition ResolveBattlefieldLayout(BattleLaunchRequest request,
            EntityId targetSystem, StarMapNodeDefinition targetNode, BattleStartSpec scenario = null)
        {
            if (_s.Battlefields == null) return null;
            string battlefieldId = request != null ? request.BattlefieldId : null;
            if (string.IsNullOrEmpty(battlefieldId) && scenario != null)
                battlefieldId = scenario.BattlefieldLayout;
            if (string.IsNullOrEmpty(battlefieldId) && !_activeStarMapSystemId.IsEmpty &&
                _activeStarMapSystemId == targetSystem && !string.IsNullOrEmpty(_activeBattlefieldId))
                battlefieldId = _activeBattlefieldId;
            if (string.IsNullOrEmpty(battlefieldId) && targetNode != null)
                battlefieldId = targetNode.BattlefieldId;
            BattlefieldLayoutDefinition layout;
            return !string.IsNullOrEmpty(battlefieldId) && _s.Battlefields.TryGet(battlefieldId, out layout)
                ? layout : null;
        }

        /// <summary>从请求或当前剧情战斗节点解析关卡模板；未配置关卡时返回 null 走旧路径。</summary>
        private BattleStartSpec ResolveScenario(BattleLaunchRequest request)
        {
            string scenarioId = request != null && !string.IsNullOrEmpty(request.ScenarioId)
                ? request.ScenarioId : _activeScenarioId;
            if (string.IsNullOrEmpty(scenarioId)) return null;
            if (_s.Scenarios == null)
                throw new InvalidOperationException("战斗关卡源未装配，无法加载关卡: " + scenarioId);
            BattleStartSpec scenario;
            if (!_s.Scenarios.TryGet(scenarioId, out scenario))
                throw new InvalidOperationException("没有战斗关卡配置: " + scenarioId);
            return scenario;
        }

        private static BattleObjective CloneObjective(BattleObjective source)
        {
            if (source == null) return null;
            return new BattleObjective
            {
                Kind = source.Kind,
                Mode = source.Mode,
                TargetId = source.TargetId,
                TimeLimitSeconds = source.TimeLimitSeconds,
                Route = CloneRouteForObjective(source.Route)
            };
        }

        private static BattleRoute CloneRouteForObjective(BattleRoute route)
        {
            if (route == null) return null;
            return new BattleRoute
            {
                RouteId = route.RouteId,
                Waypoints = route.Waypoints == null ? new Vec3[0] : (Vec3[])route.Waypoints.Clone(),
                ArrivalRadiusKm = route.ArrivalRadiusKm
            };
        }

        private static EnemyReinforcementRule CloneReinforcement(EnemyReinforcementRule source)
        {
            if (source == null) return null;
            var templates = new FleetEntry[source.Templates == null ? 0 : source.Templates.Length];
            for (int i = 0; i < templates.Length; i++)
                templates[i] = CloneFleetEntry(source.Templates[i]);
            return new EnemyReinforcementRule
            {
                Enabled = source.Enabled,
                TargetAliveEnemies = source.TargetAliveEnemies,
                MinDelaySeconds = source.MinDelaySeconds,
                MaxDelaySeconds = source.MaxDelaySeconds,
                MinSpawnDistanceKm = source.MinSpawnDistanceKm,
                MaxSpawnDistanceKm = source.MaxSpawnDistanceKm,
                MaxSpawns = source.MaxSpawns,
                Templates = templates
            };
        }

        private static FleetEntry CloneFleetEntry(FleetEntry source)
        {
            if (source == null) return null;
            return new FleetEntry
            {
                ShipId = source.ShipId,
                DefinitionId = source.DefinitionId,
                Role = source.Role,
                SquadIndex = source.SquadIndex,
                Spawn = source.Spawn,
                AutoFire = source.AutoFire,
                IsTransport = source.IsTransport,
                FollowRoute = source.FollowRoute,
                Stats = source.Stats,
                Equipment = CloneEquipment(source.Equipment),
                SkillCooldownMultiplier = source.SkillCooldownMultiplier,
                InheritedHull01 = source.InheritedHull01
            };
        }

        private static BattlefieldObstacle[] CloneObstacles(BattlefieldObstacle[] source)
        {
            if (source == null) return null;
            var result = new BattlefieldObstacle[source.Length];
            for (int i = 0; i < source.Length; i++) result[i] = source[i];
            return result;
        }

        private static BattlefieldWaypoint[] CloneWaypoints(BattlefieldWaypoint[] source)
        {
            if (source == null) return null;
            var result = new BattlefieldWaypoint[source.Length];
            for (int i = 0; i < source.Length; i++) result[i] = source[i];
            return result;
        }

        private static BattleRoute CloneRoute(BattleRoute route)
        {
            if (route == null) return null;
            return new BattleRoute
            {
                RouteId = route.RouteId,
                Waypoints = route.Waypoints == null ? new Vec3[0] : (Vec3[])route.Waypoints.Clone(),
                ArrivalRadiusKm = route.ArrivalRadiusKm
            };
        }

        private static BattleDifficultyProfile CloneDifficulty(BattleDifficultyProfile profile)
        {
            if (profile == null) return BattleDifficultyProfile.Default;
            return new BattleDifficultyProfile
            {
                Kind = profile.Kind,
                EnemyHullMultiplier = profile.EnemyHullMultiplier,
                EnemyDamageMultiplier = profile.EnemyDamageMultiplier,
                EnemyShieldMultiplier = profile.EnemyShieldMultiplier,
                RewardMultiplier = profile.RewardMultiplier
            };
        }

        /// <summary>
        /// 由持久状态解析战斗属性。数值全部来自 content/ships 的配置（经 IShipStatsSource），
        /// 这里只做「舰型 ID → 配置」的映射，不再保留第二份参数表（T01b 已删）。
        /// </summary>
        private ResolvedShipStats ResolveStats(OwnedShipState ship)
        {
            string definitionId = ship.DefinitionId.ToString();
            ResolvedShipStats stats;
            if (_s.Ships != null && _s.Ships.TryGet(definitionId, out stats)) return stats;

            // 舰队里的舰型还没进配置时，按角色退到已知舰型。显式回退而不是静默给默认属性：
            // 默认属性的血量与机动都是占位值，混进战斗会让数值结论失去意义。
            string fallback = ship.AssignedRole == FleetSquadRole.Flagship ? "ship.g_cruiser" : "ship.a_patrol";
            return StatsFor(fallback, definitionId);
        }

        /// <summary>取一份舰体配置；取不到直接抛出——缺配置是装配错误，不能拖到战斗中途才暴露。</summary>
        private ResolvedShipStats StatsFor(string definitionId, string requestedBy = null)
        {
            if (_s.Ships == null)
                throw new InvalidOperationException("舰船配置源未装配：GameServices.Ships 为空");

            ResolvedShipStats stats;
            if (_s.Ships.TryGet(definitionId, out stats)) return stats;

            throw new InvalidOperationException("没有舰船配置: " + definitionId +
                (string.IsNullOrEmpty(requestedBy) ? "" : "（请求方 " + requestedBy + "）"));
        }

        // ---- 战斗会话控制：表现层只通过门面推进，不直接持有 Combat ----
        public EntityId ActiveBattleId => _activeBattleId;
        public CommandResult SubmitCombatCommand(CombatCommand command) => _s.Combat.Submit(command);
        public CommandResult CheckBattleLock(EntityId shipId, EntityId targetId) => _s.Combat.CheckLock(shipId, targetId);
        public void StepBattle() => _s.Combat.Step();
        public BattleSnapshot ReadBattleSnapshot() => _s.Combat.ReadSnapshot();
        public BattleEvent[] DrainBattleEvents()
        {
            var events = _s.Combat.DrainEvents();
            CollectEscortReassignments(events);
            return events;
        }

        /// <summary>表现层取走战斗期产生的护航舰换位计划；取走后清空。</summary>
        public EscortReassignment[] DrainEscortReassignments()
        {
            var result = _pendingReassignments.ToArray();
            _pendingReassignments.Clear();
            return result;
        }

        private void CollectEscortReassignments(BattleEvent[] events)
        {
            if (_battleFleet == null || events == null) return;
            var spec = _s.Combat.Spec;
            if (spec == null || spec.Allies == null) return;
            for (int i = 0; i < events.Length; i++)
            {
                if (events[i].Kind != "Destroyed") continue;
                EntityId lost = events[i].TargetId;
                bool isAllyEscort = false;
                for (int j = 0; j < spec.Allies.Length; j++)
                    if (spec.Allies[j].ShipId == lost && spec.Allies[j].Role == CombatSquadRole.Escort)
                    { isAllyEscort = true; break; }
                if (!isAllyEscort) continue;
                var plan = _battleFleet.RemoveEscort(lost);
                PublishReassignment(plan);
            }
        }

        /// <summary>把换位计划同时交给仿真命令队列与表现层动画队列。</summary>
        private void PublishReassignment(EscortReassignment plan)
        {
            if (plan == null || !plan.Success || plan.Moves.Length == 0) return;
            _pendingReassignments.Add(plan);
            for (int k = 0; k < plan.Moves.Length; k++)
            {
                var move = plan.Moves[k];
                _s.Combat.Submit(new EscortSlotCommand
                {
                    ShipId = move.EscortId,
                    OffsetX = move.To.X,
                    OffsetY = move.To.Y,
                    OffsetZ = move.To.Z,
                    TransitionSeconds = 2.5f
                });
            }
        }

        /// <summary>战斗中切换护航距离档位：紧凑 2.5 / 正常 5 / 远离 12 km，循环。</summary>
        public EscortReassignment CycleEscortDistance()
        {
            if (_battleFleet == null)
                return EscortReassignment.Failed("NO_BATTLE", "当前没有战斗期舰队");
            float current = _battleFleet.EscortOrbitRadiusKm;
            float next = FleetModel.EscortDistancePresets[0];
            for (int i = 0; i < FleetModel.EscortDistancePresets.Length; i++)
            {
                float candidate = FleetModel.EscortDistancePresets[i];
                if (candidate > current + 0.05f) { next = candidate; break; }
            }
            return SetEscortDistance(next);
        }

        public EscortReassignment SetEscortDistance(float radiusKm)
        {
            if (_battleFleet == null)
                return EscortReassignment.Failed("NO_BATTLE", "当前没有战斗期舰队");
            var plan = _battleFleet.SetEscortDistance(radiusKm);
            PublishReassignment(plan);
            return plan;
        }

        public bool TryGetBattleResult(out BattleResult result) => _s.Combat.TryGetResult(out result);

        /// <summary>
        /// 战斗结算。约束：BattleId 只结算一次；整个工作流在同一事务里，
        /// 任一步失败全部回滚，包括已结算标记与剧情事实，重试不会重复发奖。
        /// </summary>
        public CommandResult SettleBattle(EntityId battleId)
        {
            BattleResult result;
            if (!_s.Combat.TryGetResult(out result)) return CommandResult.Fail("BATTLE_NOT_FINISHED", "战斗尚未结束");
            if (result.BattleId != battleId) return CommandResult.Fail("BATTLE_ID_MISMATCH", "战斗 ID 不匹配");
            if (_settledBattleIds.Contains(battleId)) return CommandResult.Fail("ALREADY_SETTLED", "该战斗已结算");
            if (_s.Fleet.Read() == null || _s.Progression.Read() == null)
                return CommandResult.Fail("INVALID_STATE", "战略状态不可用");

            // 结算元数据在开战时捕获，不读可被表现层改写的 BattleStartSpec。
            var spec = _s.Combat.Spec;
            string missionId = !string.IsNullOrEmpty(_settlementMissionId)
                ? _settlementMissionId
                : (_activeMissionId);
            EntityId targetSystem = !_settlementTargetSystemId.IsEmpty
                ? _settlementTargetSystemId
                : (spec != null ? spec.TargetSystemId : default(EntityId));
            var missionReward = _s.Rewards != null ? _s.Rewards.Get(missionId) : null;
            int winMerit = missionReward != null ? missionReward.Merit : 35;
            int winCredits = missionReward != null ? missionReward.Credits : 200;
            int meritDelta = result.Victory ? winMerit : Math.Max(1, winMerit / 7);
            int creditDelta = result.Victory ? winCredits : Math.Max(1, winCredits / 5);

            var settled = Atomic(() =>
            {
                // 舰队：逐舰回写长期损伤，击沉舰退出舰队；不再用「损失即零血」的粗糙写法。
                var reports = new List<ShipDamageReport>();
                if (result.ShipOutcomes != null)
                {
                    foreach (var o in result.ShipOutcomes)
                        reports.Add(new ShipDamageReport
                        { ShipId = o.ShipId, IsLost = o.IsLost, HullAfter01 = o.HullAfter01 });
                }
                else
                {
                    foreach (var id in result.LostAllyIds ?? new EntityId[0])
                        reports.Add(new ShipDamageReport { ShipId = id, IsLost = true, HullAfter01 = 0f });
                }
                var step = _s.Fleet.ApplyBattleDamage(reports.ToArray());
                if (!step.Success) return step;

                step = _s.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Credits, Amount = creditDelta }, "战斗奖励");
                if (!step.Success) return step;
                // 技能点节奏：胜利 3 点、失败 1 点；失败时随 Atomic 一并回滚。
                step = _s.Economy.Grant(new ResourceAmount
                { Kind = ResourceKind.SkillPoints, Amount = result.Victory ? 3 : 1 }, "战斗奖励");
                if (!step.Success) return step;
                step = _s.Progression.AwardMerit(meritDelta, result.Victory ? "战斗胜利" : "战斗参与");
                if (!step.Success) return step;
                // 晋升纳入结算，不再漏掉。
                step = _s.Progression.EvaluatePromotion();
                if (!step.Success) return step;
                step = _s.Relations.ApplyEffect(new EntityId("player"), new EntityId("npc.aomusi"),
                    RelationKind.Loyalty, result.Victory ? 5 : -5);
                if (!step.Success) return step;

                // 胜利的领域后果：主张交战星系管辖权 + 缴获残骸。都在同一事务内。
                if (result.Victory && !targetSystem.IsEmpty)
                {
                    step = _s.Navigation.ClaimSystem(targetSystem);
                    if (!step.Success) return step;
                    int wreckCount = result.DestroyedEnemyIds != null ? result.DestroyedEnemyIds.Length : 0;
                    if (wreckCount > 0)
                    {
                        step = _s.Economy.Grant(new ResourceAmount
                        { Kind = ResourceKind.Alloy, Amount = wreckCount * 10 }, "战场缴获");
                        if (!step.Success) return step;
                    }
                }

                // 每场正式战斗结算推进一个战略周期：采集会话次数在这一刻重置。
                if (_s.Collection != null) _s.Collection.ResetSessions();

                // 结算标记与事实记账也在事务内；失败时 Atomic 会一并撤销。
                _settledBattleIds.Add(battleId);
                _submittedBattles.Add(new BattleSummary
                {
                    BattleId = battleId, Victory = result.Victory,
                    DestroyedCount = result.DestroyedEnemyIds != null ? result.DestroyedEnemyIds.Length : 0
                });

                // 剧情推进也进事务：它改的 node/used choices 由 Narrative 检查点保护。
                NarrativeUpdate update;
                step = _s.Narrative.Evaluate(BuildFacts(), out update);
                if (!step.Success) return step;
                // Evaluate 请求的效果必须落地，否则战后剧情推进只改节点不发奖。
                return ApplyStoryEffects(update.RequestedEffects);
            });

            return settled;
        }

        public CommandResult ChooseStoryOption(StoryChoiceId choiceId)
        {
            var facts = BuildFacts();
            var decision = _s.Narrative.Choose(choiceId, facts);
            if (!decision.IsLegal) return CommandResult.Fail("CHOICE_ILLEGAL", decision.DenyReason);

            // 效果执行 + 节点迁移必须在同一事务里。CommitChoice 只在全部效果成功后调用。
            return Atomic(() =>
            {
                var applied = ApplyStoryEffects(decision.RequestedEffects);
                if (!applied.Success) return applied;
                return _s.Narrative.CommitChoice(choiceId);
            });
        }

        /// <summary>在调用方的事务内执行一组剧情效果请求。两条剧情路径共用，避免口径分叉。</summary>
        private CommandResult ApplyStoryEffects(StoryEffect[] effects)
        {
            foreach (var effect in effects ?? new StoryEffect[0])
            {
                CommandResult r;
                switch (effect.Kind)
                {
                    case "GrantMerit":
                        r = _s.Progression.AwardMerit(effect.Amount, "剧情效果");
                        break;
                    case "GrantResource":
                        // 旧配置未写 resourceKind 时仍按信用点发放；显式写的资源类别必须是真实资源。
                        string resource = !string.IsNullOrEmpty(effect.ResourceKind)
                            ? effect.ResourceKind : effect.TargetId;
                        ResourceKind kind;
                        if (string.IsNullOrEmpty(resource) ||
                            string.Equals(resource, "Credits", StringComparison.OrdinalIgnoreCase))
                            kind = ResourceKind.Credits;
                        else if (string.Equals(resource, "Alloy", StringComparison.OrdinalIgnoreCase))
                            kind = ResourceKind.Alloy;
                        else if (string.Equals(resource, "SkillPoints", StringComparison.OrdinalIgnoreCase))
                            kind = ResourceKind.SkillPoints;
                        else
                            return CommandResult.Fail("UNKNOWN_RESOURCE", "未知资源类别: " + resource);
                        r = _s.Economy.Grant(new ResourceAmount { Kind = kind, Amount = effect.Amount }, "剧情效果");
                        break;
                    case "AdjustRelation":
                        RelationKind relation;
                        if (!Enum.TryParse(effect.RelationKind, true, out relation)) relation = RelationKind.Suspicion;
                        r = _s.Relations.ApplyEffect(new EntityId("player"), new EntityId(effect.TargetId),
                            relation, effect.Amount);
                        break;
                    case "IncrementCounter":
                        r = CommandResult.Ok();
                        break;
                    default:
                        r = CommandResult.Fail("UNKNOWN_EFFECT", "未知效果: " + effect.Kind);
                        break;
                }
                if (!r.Success) return r;
            }
            return CommandResult.Ok();
        }

        /// <summary>
        /// 构建星图快照。星图只做展示与入口选择：
        /// 任务是否可用以剧情 hub 节点的选项为准（条件只有一份定义），
        /// 这里再把需求进度、完成次数转成可读状态。不做移动，也不预支资源。
        /// </summary>
        public StarMapSnapshot ReadStarMap()
        {
            if (_s.StarMaps == null || _s.Navigation == null || _s.Narrative == null) return null;
            var definition = _s.StarMaps.Get();
            if (definition == null) return null;

            var nav = _s.Navigation.Read();
            var story = _s.Narrative.ReadCurrentView();
            var eco = _s.Economy.Read();
            var prog = _s.Progression.Read();
            var fleet = _s.Fleet.Read();

            int credits = eco != null ? BalanceOf(eco, ResourceKind.Credits) : 0;
            int alloy = eco != null ? BalanceOf(eco, ResourceKind.Alloy) : 0;
            int skillPoints = eco != null ? BalanceOf(eco, ResourceKind.SkillPoints) : 0;

            var counters = new Dictionary<string, int>();
            if (story != null && story.Counters != null)
                foreach (var counter in story.Counters) counters[counter.Id] = counter.Value;

            var visited = new HashSet<string>();
            if (nav != null && nav.KnownSystems != null)
                foreach (var system in nav.KnownSystems)
                    if (system.IsVisited) visited.Add(system.SystemId.ToString());

            // 只有当前停在 hub 节点时，剧情选项才是「任务入口」；不在 hub 时全部显示为锁定。
            var hubChoices = new Dictionary<string, StoryChoiceView>();
            if (story != null && story.NodeId == definition.HubNodeId && story.Choices != null)
                foreach (var choice in story.Choices) hubChoices[choice.Id.ToString()] = choice;

            string currentSystem = nav != null ? nav.CurrentSystemId.ToString() : string.Empty;

            var nodeViews = new List<StarMapNodeView>();
            foreach (var node in definition.Nodes ?? new StarMapNodeDefinition[0])
            {
                StarMapLocalBodyView[] localBodies = new StarMapLocalBodyView[0];
                BattlefieldLayoutDefinition layout;
                if (_s.Battlefields != null && !string.IsNullOrEmpty(node.BattlefieldId) &&
                    _s.Battlefields.TryGet(node.BattlefieldId, out layout) && layout != null && layout.RadiusKm > 0f)
                {
                    var bodies = new List<StarMapLocalBodyView>();
                    if (layout.Obstacles != null)
                        foreach (var rock in layout.Obstacles)
                            bodies.Add(new StarMapLocalBodyView
                            {
                                Id = rock.Id.ToString(),
                                OffsetX = (rock.PositionKm.X - layout.CenterKm.X) / layout.RadiusKm,
                                OffsetY = (rock.PositionKm.Y - layout.CenterKm.Y) / layout.RadiusKm,
                                OffsetZ = (rock.PositionKm.Z - layout.CenterKm.Z) / layout.RadiusKm,
                                Radius01 = rock.RadiusKm / layout.RadiusKm
                            });
                    localBodies = bodies.ToArray();
                }
                float clusterRadius = StellarDistribution.Radius(definition, node);
                var catalog = StellarDistribution.Catalog(definition.WorldSeed, node, clusterRadius);
                var lighting = node.PrimaryStar == null ? StellarLighting.Empty : new StellarLighting(catalog);
                nodeViews.Add(new StarMapNodeView
                {
                    Morphology = StellarDistribution.Morphology(node.SystemId),
                    ClusterRadiusLightMinutes = clusterRadius,
                    PrimaryStar = node.PrimaryStar,
                    Lighting = lighting,
                    Stars = Array.ConvertAll(catalog, star => new StellarPoint(star)),
                    SystemId = node.SystemId, Name = node.Name, Kind = node.Kind,
                    Description = node.Description, Threat = node.Threat, X = node.X, Y = node.Y,
                    WorldX = node.WorldX, WorldY = node.WorldY, WorldZ = node.WorldZ,
                    StarClass = node.StarClass, BattlefieldId = node.BattlefieldId,
                    Starlight01 = lighting.Sources.Count > 0 ? lighting.Light01 : node.Starlight01, Neighbors = node.Neighbors ?? new string[0],
                    IsCurrent = string.Equals(node.SystemId, currentSystem, StringComparison.Ordinal),
                    IsVisited = visited.Contains(node.SystemId),
                    LocalBodies = localBodies
                });
            }

            int merit = prog != null ? prog.Merit : 0;
            var missionViews = new List<StarMapMissionView>();
            foreach (var mission in definition.Missions ?? new StarMapMissionDefinition[0])
            {
                StoryChoiceView choice = null;
                bool linked = !string.IsNullOrEmpty(mission.StartChoiceId)
                    && hubChoices.TryGetValue(mission.StartChoiceId, out choice);
                if (!linked) choice = null;

                bool available = linked && choice != null && choice.Available;
                int counterValue = CounterValue(counters, mission.RequiredCounterId);
                if (!string.IsNullOrEmpty(mission.RequiredCounterId) && counterValue < mission.RequiredCounterValue)
                    available = false;
                if (mission.RequiredMerit > 0 && merit < mission.RequiredMerit) available = false;
                // 调职这类不以战斗结束的任务没有 missionId，但入口仍然是 hub 选项，照常可接。

                string lockHint = null;
                if (!linked) lockHint = "需在舰队整备节点接取";
                else if (choice != null && !string.IsNullOrEmpty(choice.RequirementHint))
                    lockHint = choice.RequirementHint;

                int completion = CounterValue(counters, mission.CompletionCounterId);
                string status = !available ? "锁定" : completion > 0 ? "可再次接取" : "可接取";

                missionViews.Add(new StarMapMissionView
                {
                    Key = mission.Key, Title = mission.Title, Category = mission.Category,
                    Difficulty = mission.Difficulty, Summary = mission.Summary, Objective = mission.Objective,
                    RewardHint = mission.RewardHint, MissionId = mission.MissionId,
                    StartChoiceId = mission.StartChoiceId, TargetSystemId = mission.TargetSystemId,
                    BattlefieldId = mission.BattlefieldId,
                    RequiredCounterId = mission.RequiredCounterId,
                    RequiredCounterValue = mission.RequiredCounterValue, RequiredMerit = mission.RequiredMerit,
                    CompletionCounterId = mission.CompletionCounterId, Order = mission.Order,
                    MarkerOffsetX = mission.MarkerOffsetX, MarkerOffsetY = mission.MarkerOffsetY,
                    Available = available, Status = status, LockHint = lockHint, CompletionCount = completion
                });
            }
            missionViews.Sort((a, b) => a.Order.CompareTo(b.Order));

            int fleetShips = 0;
            if (fleet != null && fleet.Ships != null)
                foreach (var ship in fleet.Ships)
                    if (ship.IsInFleet) fleetShips++;

            return new StarMapSnapshot
            {
                MapId = definition.Id,
                Title = definition.Title,
                Subtitle = definition.Subtitle,
                HubNodeId = definition.HubNodeId,
                CurrentSystemId = nav != null ? nav.CurrentSystemId : default(EntityId),
                Credits = credits,
                Alloy = alloy,
                SkillPoints = skillPoints,
                Merit = merit,
                FleetShips = fleetShips,
                WorldSeed = definition.WorldSeed,
                WorldStarCount = definition.WorldStarCount,
                Nodes = nodeViews.ToArray(),
                Missions = missionViews.ToArray()
            };
        }

        /// <summary>
        /// 接取星图任务。所有校验与推进仍走剧情选项这一条既有路径，
        /// 星图不另开一套任务状态机；表现层只负责点击。
        /// </summary>
        public CommandResult StartStarMapMission(string missionKey)
        {
            if (string.IsNullOrEmpty(missionKey))
                return CommandResult.Fail("BAD_MISSION_KEY", "星图任务键为空");

            var snapshot = ReadStarMap();
            if (snapshot == null)
                return CommandResult.Fail("NO_STAR_MAP", "星图未装配");

            StarMapMissionView mission = null;
            foreach (var candidate in snapshot.Missions)
                if (candidate.Key == missionKey) { mission = candidate; break; }

            if (mission == null)
                return CommandResult.Fail("MISSION_NOT_FOUND", "未知星图任务: " + missionKey);
            if (!mission.Available)
                return CommandResult.Fail("MISSION_LOCKED",
                    string.IsNullOrEmpty(mission.LockHint) ? "任务尚未解锁" : mission.LockHint);

            var result = ChooseStoryOption(new StoryChoiceId(mission.StartChoiceId));
            if (result.Success)
            {
                _activeStarMapSystemId = new EntityId(mission.TargetSystemId);
                _activeBattlefieldId = mission.BattlefieldId;
                _activeScenarioId = null;
                if (string.IsNullOrEmpty(_activeBattlefieldId))
                {
                    var node = FindStarMapNode(_activeStarMapSystemId);
                    if (node != null) _activeBattlefieldId = node.BattlefieldId;
                }
            }
            return result;
        }

        private static int CounterValue(Dictionary<string, int> counters, string id)
        {
            int value;
            return !string.IsNullOrEmpty(id) && counters.TryGetValue(id, out value) ? value : 0;
        }

        /// <summary>武器库只读视图：余额取自真实经济账本，等级取自升级服务。</summary>
        public EquipmentUpgradeView ReadEquipment()
        {
            if (_s.EquipmentUpgrades == null) return null;
            var eco = _s.Economy != null ? _s.Economy.Read() : null;
            var view = _s.EquipmentUpgrades.Read(ReadFleet(), BalanceOf(eco, ResourceKind.Credits),
                BalanceOf(eco, ResourceKind.Alloy));
            if (view != null)
            {
                view.SkillPoints = BalanceOf(eco, ResourceKind.SkillPoints);
                view.EscortStorageUsed = CountStoredEscorts(ReadFleet());
                view.EscortStorageCapacity = ReadEscortStorageCapacity();
            }
            return view;
        }

        /// <summary>仓库中占用的护航舰数量：不含主舰，已击毁的残骸不占仓储名额。</summary>
        private static int CountStoredEscorts(FleetSnapshot fleet)
        {
            if (fleet == null || fleet.Ships == null) return 0;
            int count = 0;
            foreach (var ship in fleet.Ships)
                if (ship != null && ship.AssignedRole == FleetSquadRole.Escort &&
                    ship.Readiness != ShipReadiness.Destroyed) count++;
            return count;
        }

        /// <summary>护航舰仓储上限 = 基础值 + 技能树「护航仓储」增量。</summary>
        private int ReadEscortStorageCapacity()
        {
            var bonus = _s.SkillTree != null ? _s.SkillTree.ReadBonuses() : new SkillTreeBonus();
            return FleetRules.BaseEscortStorageCapacity + bonus.EscortStorageCapacityDelta;
        }

        /// <summary>商店只读视图：余额、仓储占用与商品可买状态。</summary>
        public ShopView ReadShop()
        {
            if (_s.Shop == null) return null;
            var eco = _s.Economy != null ? _s.Economy.Read() : null;
            return _s.Shop.Read(BalanceOf(eco, ResourceKind.Credits), BalanceOf(eco, ResourceKind.Alloy),
                CountStoredEscorts(_s.Fleet != null ? _s.Fleet.Read() : null), ReadEscortStorageCapacity());
        }

        /// <summary>
        /// 购买商品：校验仓储容量与余额 → 扣信用点与合金 → 记账 → 写入仓库，全程一个事务。
        /// 任一环节失败都会回滚已扣资源与仓储计数。
        /// </summary>
        public CommandResult BuyShopItem(string itemId)
        {
            if (_s.Shop == null) return CommandResult.Fail("NO_SHOP", "商店服务未装载");
            if (_s.Economy == null) return CommandResult.Fail("NO_ECONOMY", "经济服务未装载");
            if (_s.Fleet == null) return CommandResult.Fail("NO_FLEET", "舰队服务未装载");

            var fleet = _s.Fleet.Read();
            var eco = _s.Economy.Read();
            int credits = BalanceOf(eco, ResourceKind.Credits);
            int alloy = BalanceOf(eco, ResourceKind.Alloy);
            int used = CountStoredEscorts(fleet);
            int capacity = ReadEscortStorageCapacity();

            ShopItemDefinition item;
            string reason;
            var check = _s.Shop.CanBuy(itemId, credits, alloy, used, capacity, out item, out reason);
            if (!check.Success) return check;
            if (item.Kind != ShopItemKind.EscortShip)
                return CommandResult.Fail("SHOP_ITEM_UNSUPPORTED", "当前不支持该商品类型");

            EntityId shipId = NextShopShipId(fleet);
            return Atomic(() =>
            {
                CommandResult step;
                if (item.Credits > 0)
                {
                    step = _s.Economy.Pay(new ResourceAmount
                    { Kind = ResourceKind.Credits, Amount = item.Credits }, "商店购买");
                    if (!step.Success) return step;
                }
                if (item.Alloy > 0)
                {
                    step = _s.Economy.Pay(new ResourceAmount
                    { Kind = ResourceKind.Alloy, Amount = item.Alloy }, "商店购买");
                    if (!step.Success) return step;
                }
                ShopItemDefinition bought;
                step = _s.Shop.ApplyPurchase(itemId, out bought);
                if (!step.Success) return step;
                return _s.Fleet.AddShip(new OwnedShipState
                {
                    ShipId = shipId,
                    DefinitionId = new ContentId(item.DefinitionId),
                    Name = item.Name,
                    HullIntegrity01 = 1f,
                    IsInFleet = true,
                    AssignedRole = FleetSquadRole.Escort,
                    SquadIndex = 0,
                    Readiness = ShipReadiness.Ready
                });
            });
        }

        /// <summary>为商店新舰生成不与现有舰船冲突的稳定编号。</summary>
        private static EntityId NextShopShipId(FleetSnapshot fleet)
        {
            int index = 1;
            if (fleet != null && fleet.Ships != null) index = fleet.Ships.Length + 1;
            while (true)
            {
                var id = new EntityId("ship.shop." + index);
                bool exists = false;
                if (fleet != null && fleet.Ships != null)
                    foreach (var ship in fleet.Ships)
                        if (ship != null && ship.ShipId == id) { exists = true; break; }
                if (!exists) return id;
                index++;
            }
        }

        /// <summary>技能树只读视图。</summary>
        public SkillTreeView ReadSkillTree()
        {
            if (_s.SkillTree == null) return null;
            var eco = _s.Economy != null ? _s.Economy.Read() : null;
            return _s.SkillTree.Read(BalanceOf(eco, ResourceKind.SkillPoints));
        }

        /// <summary>消耗技能点点亮/升级一个技能树节点。</summary>
        public CommandResult UpgradeSkillNode(string nodeId)
        {
            if (_s.SkillTree == null) return CommandResult.Fail("NO_SKILL_TREE", "技能树服务未装载");
            if (_s.Economy == null) return CommandResult.Fail("NO_ECONOMY", "经济服务未装载");
            int available = BalanceOf(_s.Economy.Read(), ResourceKind.SkillPoints);
            int cost;
            string reason;
            var check = _s.SkillTree.CanUpgradeNode(nodeId, available, out cost, out reason);
            if (!check.Success) return check;
            return Atomic(() =>
            {
                var pay = _s.Economy.Pay(new ResourceAmount
                { Kind = ResourceKind.SkillPoints, Amount = cost }, "技能升级");
                if (!pay.Success) return pay;
                int applied;
                return _s.SkillTree.ApplyUpgradeNode(nodeId, out applied);
            });
        }

        /// <summary>战前编成：把一艘舰船调入指定舰队（0 起始编号），主舰目标被占用时互换位置。</summary>
        public CommandResult AssignShipSquad(EntityId shipId, int squadIndex)
        {
            if (_s.Fleet == null) return CommandResult.Fail("NO_FLEET", "舰队服务未装载");
            return _s.Fleet.AssignSquad(shipId, squadIndex);
        }

        public CommandResult ApplyFormation(Dictionary<EntityId, int> assignments) =>
            _s.Fleet.ApplyFormation(assignments);

        /// <summary>战前编成视图：列出武器库全部舰船、所属舰队、可出击状态与携带上限。</summary>
        public PreBattleView ReadPreBattleView() => ReadPreBattleView(null);

        /// <summary>按玩家已选舰船返回战前选舰视图；selectedIds 为 null 时自动推荐（先主舰后护航舰）。</summary>
        public PreBattleView ReadPreBattleView(EntityId[] selectedIds)
        {
            var fleet = _s.Fleet != null ? _s.Fleet.Read() : null;
            int maxShips = DefaultMaxAllyShips;
            int maxFlagships = DefaultMaxAllyFlagships;
            var story = _s.Narrative != null ? _s.Narrative.ReadCurrentView() : null;
            if (story != null && story.Battle != null && story.Battle.MaxAllyShips > 0)
            {
                maxShips = story.Battle.MaxAllyShips;
                maxFlagships = story.Battle.MaxAllyFlagships;
                if (maxFlagships <= 0 || maxFlagships > maxShips) maxFlagships = maxShips;
            }
            else if (_s.DemoScenario != null && _s.DemoScenario.MaxAllyShips > 0)
            {
                maxShips = _s.DemoScenario.MaxAllyShips;
                maxFlagships = _s.DemoScenario.MaxAllyFlagships > 0
                    ? _s.DemoScenario.MaxAllyFlagships : maxShips;
            }
            if (maxFlagships <= 0 || maxFlagships > maxShips) maxFlagships = maxShips;

            var view = new PreBattleView
            {
                Title = "出击准备 · 舰队编成",
                MaxShips = maxShips,
                MaxFlagships = maxFlagships,
                Ships = new PreBattleShipOption[0]
            };
            if (fleet == null || fleet.Ships == null) return view;
            // 先找出仍然有效（在舰册、未击毁、有舰体）的主舰所在舰队，
            // 没有主舰的舰队里的护航舰不能被误标为可出击。
            var squadsWithFlagship = new HashSet<int>();
            foreach (var ship in fleet.Ships)
            {
                if (ship == null || ship.AssignedRole != FleetSquadRole.Flagship) continue;
                if (ship.IsInFleet && _s.Fleet.IsLaunchable(ship.ShipId))
                    squadsWithFlagship.Add(ship.SquadIndex);
            }
            var options = new List<PreBattleShipOption>();
            foreach (var ship in fleet.Ships)
            {
                if (ship == null) continue;
                string defId = ship.DefinitionId.ToString();
                bool isFlagship = ship.AssignedRole == FleetSquadRole.Flagship;
                bool launchable = ship.IsInFleet && _s.Fleet.IsLaunchable(ship.ShipId);
                bool hasFlagship = isFlagship || squadsWithFlagship.Contains(ship.SquadIndex);
                bool ready = launchable && hasFlagship;
                bool destroyed = ship.Readiness == ShipReadiness.Destroyed;
                float maxHull = _s.Ships != null ? RepairMaxHull(ship) : 0f;
                string status = destroyed ? "已击毁" :
                    !launchable ? "不可出击" :
                    ship.SquadIndex == FleetRules.EscortReserve ? "公共储备" :
                    !hasFlagship ? "需主舰" :
                    ship.HullIntegrity01 >= RepairFullThreshold ? "战备就绪" : "受损出击";
                options.Add(new PreBattleShipOption
                {
                    ShipId = ship.ShipId,
                    Name = string.IsNullOrEmpty(ship.Name) ? ship.ShipId.ToString() : ship.Name,
                    DefinitionId = defId,
                    AssignedRole = ship.AssignedRole,
                    SquadIndex = ship.SquadIndex,
                    ShipClass = ShipClassNames.Label(defId),
                    IsFlagship = isFlagship,
                    IsInFleet = ship.IsInFleet,
                    IsDestroyed = destroyed,
                    CanDeploy = ready,
                    HullIntegrity01 = ClampRepair01(ship.HullIntegrity01),
                    MaxHull = maxHull,
                    StatusText = status,
                    Reason = destroyed ? "已击毁，保留在武器库中但不可出击或维修" :
                        !launchable ? "当前不可出击" :
                        !hasFlagship ? "所在舰队未配置主舰" : null
                });
            }
            options.Sort((a, b) =>
            {
                int order = a.SquadIndex.CompareTo(b.SquadIndex);
                if (order != 0) return order;
                order = (a.IsFlagship ? 0 : 1).CompareTo(b.IsFlagship ? 0 : 1);
                if (order != 0) return order;
                return string.CompareOrdinal(a.ShipId.ToString(), b.ShipId.ToString());
            });

            HashSet<EntityId> wanted = selectedIds != null ? new HashSet<EntityId>(selectedIds) : null;
            if (wanted != null)
            {
                // 先标记主舰；护航舰只有在所属分队主舰也被选中且可出击时才跟随选中。
                foreach (var option in options)
                    option.Selected = option.CanDeploy && option.IsFlagship && wanted.Contains(option.ShipId);
                foreach (var option in options)
                {
                    if (option.IsFlagship) continue;
                    bool hasFlagship = false;
                    foreach (var flagship in options)
                        if (flagship.IsFlagship && flagship.Selected &&
                            flagship.SquadIndex == option.SquadIndex) { hasFlagship = true; break; }
                    option.Selected = option.CanDeploy && wanted.Contains(option.ShipId) && hasFlagship;
                }
            }
            else
            {
                // 没有显式选择时给出推荐：先把可出击主舰填到主舰上限，再补已选主舰分队的护航舰到总数上限。
                int pickedFlagships = 0, pickedTotal = 0;
                foreach (var option in options)
                {
                    if (!option.CanDeploy || !option.IsFlagship) continue;
                    if (pickedTotal >= maxShips || pickedFlagships >= maxFlagships) continue;
                    option.Selected = true;
                    pickedFlagships++;
                    pickedTotal++;
                }
                foreach (var option in options)
                {
                    if (!option.CanDeploy || option.IsFlagship) continue;
                    if (pickedTotal >= maxShips) continue;
                    bool hasFlagship = false;
                    foreach (var flagship in options)
                        if (flagship.IsFlagship && flagship.Selected &&
                            flagship.SquadIndex == option.SquadIndex) { hasFlagship = true; break; }
                    if (!hasFlagship) continue;
                    option.Selected = true;
                    pickedTotal++;
                }
            }
            view.Ships = options.ToArray();
            return view;
        }

        public ResourceCollectionView ReadCollection()
            => _s.Collection != null ? _s.Collection.Read() : null;

        /// <summary>
        /// 战舰维修页只读视图。费用只取决于缺失的舰体比例与舰型最大血量，
        /// 且必须与战斗内实际使用的血量口径一致（我方护航舰带护航舰体加成）。
        /// </summary>
        public FleetRepairView ReadRepairView()
        {
            if (_s.Fleet == null) return null;
            var fleet = _s.Fleet.Read();
            int alloy = _s.Economy != null ? BalanceOf(_s.Economy.Read(), ResourceKind.Alloy) : 0;
            var ships = new List<ShipRepairView>();
            if (_s.Ships != null && fleet != null && fleet.Ships != null)
            {
                foreach (var ship in fleet.Ships)
                {
                    if (ship == null) continue;
                    ships.Add(BuildRepairView(ship, alloy));
                }
            }
            ships.Sort((a, b) =>
            {
                int order = a.SquadIndex.CompareTo(b.SquadIndex);
                if (order != 0) return order;
                order = ((int)a.AssignedRole).CompareTo((int)b.AssignedRole);
                if (order != 0) return order;
                return string.CompareOrdinal(a.ShipId.ToString(), b.ShipId.ToString());
            });
            return new FleetRepairView { Alloy = alloy, Ships = ships.ToArray() };
        }

        /// <summary>花钱维修一艘受损舰：校验 → 扣合金 → 恢复满完整度并回到 Ready，全程一个事务。</summary>
        public CommandResult RepairShip(EntityId shipId)
        {
            if (_s.Fleet == null) return CommandResult.Fail("NO_FLEET", "舰队服务未装载");
            if (_s.Economy == null) return CommandResult.Fail("NO_ECONOMY", "经济服务未装载");
            if (_s.Ships == null) return CommandResult.Fail("NO_SHIPS", "舰船配置源未装配");

            var fleet = _s.Fleet.Read();
            OwnedShipState ship = null;
            if (fleet != null && fleet.Ships != null)
                foreach (var candidate in fleet.Ships)
                    if (candidate != null && candidate.ShipId == shipId) { ship = candidate; break; }
            if (ship == null) return CommandResult.Fail("SHIP_NOT_FOUND", "舰船不存在: " + shipId);
            if (ship.Readiness == ShipReadiness.Destroyed)
                return CommandResult.Fail("SHIP_DESTROYED", "已击沉舰船无法维修");
            if (!ship.IsInFleet)
                return CommandResult.Fail("SHIP_NOT_IN_FLEET", "该舰不在舰队中: " + shipId);

            float integrity = ClampRepair01(ship.HullIntegrity01);
            if (integrity >= RepairFullThreshold)
                return CommandResult.Fail("SHIP_NOT_DAMAGED", "舰体完好，无需维修");
            int cost = RepairCost(RepairMaxHull(ship), integrity);
            if (cost <= 0) return CommandResult.Fail("SHIP_NOT_DAMAGED", "舰体完好，无需维修");

            return Atomic(() =>
            {
                var pay = _s.Economy.Pay(new ResourceAmount
                { Kind = ResourceKind.Alloy, Amount = cost }, "战舰维修");
                if (!pay.Success) return pay;
                return _s.Fleet.Repair(shipId);
            });
        }

        private ShipRepairView BuildRepairView(OwnedShipState ship, int alloy)
        {
            float maxHull = RepairMaxHull(ship);
            float integrity = ClampRepair01(ship.HullIntegrity01);
            int maxHullInt = (int)Math.Round(maxHull, MidpointRounding.AwayFromZero);
            int currentHull = (int)Math.Round(maxHull * integrity, MidpointRounding.AwayFromZero);
            if (currentHull > maxHullInt) currentHull = maxHullInt;
            if (currentHull < 0) currentHull = 0;
            int missingHull = maxHullInt - currentHull;
            bool destroyed = ship.Readiness == ShipReadiness.Destroyed;
            bool full = integrity >= RepairFullThreshold;
            int cost = destroyed || full ? 0 : RepairCost(maxHull, integrity);

            string reason = null;
            bool canRepair = true;
            if (destroyed)
            {
                canRepair = false;
                reason = "已击沉，无法维修";
            }
            else if (!ship.IsInFleet)
            {
                canRepair = false;
                reason = "不在舰队中，无法维修";
            }
            else if (full)
            {
                canRepair = false;
                reason = "舰体完好，无需维修";
            }
            else if (cost > alloy)
            {
                canRepair = false;
                reason = "合金不足（需 " + cost + "）";
            }

            return new ShipRepairView
            {
                ShipId = ship.ShipId,
                Name = string.IsNullOrEmpty(ship.Name) ? ship.ShipId.ToString() : ship.Name,
                DefinitionId = ship.DefinitionId.ToString(),
                ShipClass = ShipClassNames.Label(ship.DefinitionId.ToString()),
                AssignedRole = ship.AssignedRole,
                SquadIndex = ship.SquadIndex,
                IsInFleet = ship.IsInFleet,
                HullIntegrity01 = integrity,
                Readiness = ship.Readiness,
                MaxHull = maxHullInt,
                CurrentHull = currentHull,
                MissingHull = missingHull,
                AlloyCost = cost,
                CanRepair = canRepair,
                Reason = reason
            };
        }

        /// <summary>维修与战场使用同一份最大血量：我方护航舰在战斗内走护航舰体加成，并叠加装备强化与技能树血量增益。</summary>
        private float RepairMaxHull(OwnedShipState ship)
        {
            var stats = ResolveStats(ship);
            if (ship.AssignedRole == FleetSquadRole.Escort) stats = stats.ForEscortHull();
            float ignoredCooldown;
            var bonus = _s.SkillTree != null ? _s.SkillTree.ReadBonuses() : new SkillTreeBonus();
            stats = ApplyAllyUpgrades(stats, ReadUpgradeLevels(ship), bonus,
                ship.AssignedRole == FleetSquadRole.Escort, out ignoredCooldown);
            return stats.MaxHull > 0f ? stats.MaxHull : 0f;
        }

        private static int RepairCost(float maxHull, float integrity01)
        {
            float missing = 1f - ClampRepair01(integrity01);
            if (missing <= 0f || maxHull <= 0f) return 0;
            double raw = (double)maxHull * missing * RepairAlloyPerHullPoint;
            int cost = (int)Math.Ceiling(raw - 1e-6);
            return cost < 1 ? 1 : cost;
        }

        private static float ClampRepair01(float value)
        {
            if (float.IsNaN(value) || value < 0f) return 0f;
            return value > 1f ? 1f : value;
        }

        /// <summary>
        /// 升级武器库中一艘舰船的一个维度：
        /// 校验角色/战备状态、扣两种资源、记录等级、血量上限提升时保持当前已损失生命不变，全程一个事务。
        /// </summary>
        public CommandResult UpgradeEquipment(EntityId shipId, string dimensionId)
        {
            if (_s.EquipmentUpgrades == null)
                return CommandResult.Fail("NO_EQUIPMENT_UPGRADE", "装备升级服务未装载");
            if (_s.Economy == null)
                return CommandResult.Fail("NO_ECONOMY", "经济服务未装载");

            var fleet = ReadFleet();
            if (fleet == null || fleet.Ships == null)
                return CommandResult.Fail("SHIP_NOT_OWNED", "该舰不在永久舰册中");
            OwnedShipState targetShip = null;
            foreach (var ship in fleet.Ships)
                if (ship != null && ship.ShipId == shipId) { targetShip = ship; break; }
            if (targetShip == null)
                return CommandResult.Fail("SHIP_NOT_OWNED", "该舰不在永久舰册中");
            if (targetShip.Readiness == ShipReadiness.Destroyed)
                return CommandResult.Fail("SHIP_DESTROYED", "已击毁舰船无法升级");
            if (!targetShip.IsInFleet)
                return CommandResult.Fail("SHIP_NOT_IN_FLEET", "该舰不在舰队中，无法升级");

            UpgradeCost cost;
            string reason;
            var check = _s.EquipmentUpgrades.CanUpgrade(targetShip.ShipId, targetShip.AssignedRole,
                dimensionId, out cost, out reason);
            if (!check.Success) return check;

            bool hullUpgrade = string.Equals(dimensionId, "hull", StringComparison.Ordinal);
            float oldMaxHull = hullUpgrade ? RepairMaxHull(targetShip) : 0f;

            return Atomic(() =>
            {
                var step = _s.Economy.Pay(new ResourceAmount
                { Kind = ResourceKind.Credits, Amount = cost.Credits }, "装备升级");
                if (!step.Success) return step;
                step = _s.Economy.Pay(new ResourceAmount
                { Kind = ResourceKind.Alloy, Amount = cost.Alloy }, "装备升级");
                if (!step.Success) return step;

                UpgradeCost applied;
                var upgrade = _s.EquipmentUpgrades.ApplyUpgrade(targetShip.ShipId, targetShip.AssignedRole,
                    dimensionId, out applied);
                if (!upgrade.Success) return upgrade;

                if (hullUpgrade && oldMaxHull > 0f)
                {
                    // 血量上限提高后当前生命保持原值：按旧上限算出的当前生命折算成新完整度，
                    // 已经损失的生命不会被这次升级补回来。
                    float after = RepairMaxHull(targetShip);
                    if (after > 0f)
                    {
                        float current = oldMaxHull * ClampRepair01(targetShip.HullIntegrity01);
                        var damaged = _s.Fleet.ApplyBattleDamage(new[]
                        {
                            new ShipDamageReport
                            {
                                ShipId = targetShip.ShipId,
                                IsLost = false,
                                HullAfter01 = ClampRepair01(current / after)
                            }
                        });
                        if (!damaged.Success) return damaged;
                    }
                }
                return upgrade;
            });
        }

        /// <summary>进入矿洞：每个战略周期只能开启一次采集会话，进入时即消耗本次机会。</summary>
        public CommandResult BeginMining()
        {
            if (_s.Collection == null)
                return CommandResult.Fail("NO_COLLECTION", "资源采集服务未装载");
            return _s.Collection.StartSession();
        }

        /// <summary>离开矿洞（手动退出或生命归零）：结束当前采集会话，之后需等下一场战斗结算重置。</summary>
        public CommandResult EndMining()
        {
            if (_s.Collection == null) return CommandResult.Ok();
            return _s.Collection.EndSession();
        }

        /// <summary>矿洞内每挖到一块矿石：按块折算合金并交给经济服务入账，不设数量上限。</summary>
        public CommandResult CollectAlloy()
        {
            if (_s.Collection == null)
                return CommandResult.Fail("NO_COLLECTION", "资源采集服务未装载");
            if (_s.Economy == null)
                return CommandResult.Fail("NO_ECONOMY", "经济服务未装载");

            return Atomic(() =>
            {
                int alloy;
                var step = _s.Collection.CompleteOre(out alloy);
                if (!step.Success) return step;
                return _s.Economy.Grant(new ResourceAmount
                { Kind = ResourceKind.Alloy, Amount = alloy }, "资源采集");
            });
        }

        private static int BalanceOf(EconomySnapshot snapshot, ResourceKind kind)
        {
            if (snapshot == null || snapshot.Balances == null) return 0;
            foreach (var balance in snapshot.Balances)
                if (balance != null && balance.Kind == kind) return balance.Amount;
            return 0;
        }

        public CommandResult PerformPoliticalAction(EntityId actor, string actionId)
        {
            string reason;
            var check = _s.Relations.CanPerform(actor, actionId, out reason);
            if (!check.Success) return CommandResult.Fail("POLITICAL_BLOCKED", reason);
            // 真正执行：举报成功提升对举报者的忠诚、降低对目标的猜疑。
            return Atomic(() =>
                _s.Relations.ApplyEffect(actor, new EntityId("npc.aomusi"), RelationKind.Loyalty, 5));
        }

        public StoryView ReadStory() => _s.Narrative.ReadCurrentView();
        public NavigationSnapshot ReadNavigation() => _s.Navigation.Read();
        public FleetSnapshot ReadFleet() => _s.Fleet.Read();
        public EconomySnapshot ReadEconomy() => _s.Economy.Read();
        public ProgressionSnapshot ReadProgression() => _s.Progression.Read();
        public RelationsSnapshot ReadRelations() => _s.Relations.Read();
        public OfficerAdvice ReadAdvice()
            => _s.Advisor.Analyze(new VisibleIntel { KnownEnemyIds = new[] { new EntityId("enemy.001") },
                CurrentSystemId = _s.Navigation.Read().CurrentSystemId.ToString(), ObjectiveText = "歼灭巡逻编队" });

        private NarrativeFacts BuildFacts()
        {
            var eco = _s.Economy.Read();
            var prog = _s.Progression.Read();
            int credits = 0, alloy = 0;
            foreach (var b in eco.Balances)
            {
                if (b.Kind == ResourceKind.Credits) credits = b.Amount;
                else if (b.Kind == ResourceKind.Alloy) alloy = b.Amount;
            }
            BattleSummary last = _submittedBattles.Count > 0
                ? _submittedBattles[_submittedBattles.Count - 1] : null;
            return new NarrativeFacts
            {
                CurrentSystemId = _s.Navigation.Read().CurrentSystemId,
                RankId = prog.RankId, Credits = credits, Alloy = alloy, Merit = prog.Merit,
                ActiveMissionId = _activeMissionId,
                MissionCompleted = new[] { _submittedBattles.Count > 0 },
                SubmittedBattles = _submittedBattles.ToArray(),
                LastCompletedBattle = last
            };
        }
    }
}
