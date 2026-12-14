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
        /// <summary>
        /// 舰体配置源（content/ships 解析结果）。进战斗前由它解析属性，
        /// 应用层不认识 JSON，也不留第二份数值表。Bootstrap 装配，测试可注入内置表。
        /// </summary>
        public IShipStatsSource Ships;
        public IStrategicAdvisor Advisor;
        public ITacticalHintProvider TacticalHints;
        /// <summary>任务奖励来源。为空时用代码里的安全默认值。</summary>
        public IMissionRewardSource Rewards;
        /// <summary>星图定义源。为空时表现层不显示星图，剧情面板照常工作。</summary>
        public IStarMapDefinitionSource StarMaps;
    }

    /// <summary>应用层门面，供表现层调用。表现层不接触任何 Domain。</summary>
    public sealed class CampaignFacade
    {
        private readonly GameServices _s;
        private readonly HashSet<EntityId> _settledBattleIds = new HashSet<EntityId>();
        private readonly List<BattleSummary> _submittedBattles = new List<BattleSummary>();
        private EntityId _activeBattleId;
        private string _activeMissionId = "mission.first_contact";
        private readonly EntityId _playerFlagshipId = new EntityId("ship.flag.001");
        /// <summary>战斗期舰队副本：击沉事件在这里产生换位计划，不污染持久舰队状态。</summary>
        private FleetModel _battleFleet;
        private readonly List<EscortReassignment> _pendingReassignments = new List<EscortReassignment>();

        public CampaignFacade(GameServices services) { _s = services; }

        public CommandResult StartCampaign()
        {
            if (_s.Narrative == null) return CommandResult.Fail("NO_NARRATIVE", "剧情模块未装配");
            NarrativeUpdate update;
            return _s.Narrative.Evaluate(BuildFacts(), out update);
        }

        /// <summary>
        /// 战斗节点的任务 ID 由剧情决定。表现层先调用它，再 LaunchBattle；
        /// 不能由战斗层反查剧情，也不让表现层自己改任务状态。
        /// </summary>
        public CommandResult PrepareStoryBattle()
        {
            var view = ReadStory();
            if (view == null || view.Battle == null || string.IsNullOrEmpty(view.Battle.MissionId))
                return CommandResult.Fail("NO_STORY_BATTLE", "当前剧情节点不是战斗节点");
            _activeMissionId = view.Battle.MissionId;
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

        /// <summary>启动战斗。出战舰按战备状态过滤，并把长期损伤继承进战斗属性。</summary>
        public BattleStartSpec LaunchBattle(EntityId[] enemyShipIds, EntityId? targetSystemId = null)
        {
            var fleet = _s.Fleet.Read();
            var fleetModel = fleet.Fleet;
            _battleFleet = fleetModel == null ? null : fleetModel.Clone();
            _pendingReassignments.Clear();
            var currentSystem = _s.Navigation.Read().CurrentSystemId;
            var allies = new List<FleetEntry>();
            var escortCounts = new int[BattleRules.MaxSquads];
            var escortIndices = new int[BattleRules.MaxSquads];
            foreach (var member in fleet.Ships)
                if (member.IsInFleet && _s.Fleet.IsLaunchable(member.ShipId))
                {
                    if (member.SquadIndex < 0 || member.SquadIndex >= BattleRules.MaxSquads)
                        throw new InvalidOperationException("舰船分队编号越界：" + member.ShipId);
                    if (member.AssignedRole != FleetSquadRole.Flagship)
                        escortCounts[member.SquadIndex]++;
                }
            foreach (var ship in fleet.Ships)
            {
                if (!ship.IsInFleet || !_s.Fleet.IsLaunchable(ship.ShipId)) continue;
                // 演示战场统一按 1/5 缩放：友军网格必须与半径同步缩小，
                // 否则会落到 700 km 边界之外。护航舰的局部槽位（4.5 km）不缩放。
                float lateral = (ship.SquadIndex % 2) * 240f - 120f;
                float forward = (ship.SquadIndex / 2) * 120f - 60f;
                float vertical = 0f;
                bool isEscort = ship.AssignedRole != FleetSquadRole.Flagship;
                if (isEscort)
                {
                    FleetSlotOffset offset;
                    if (fleetModel != null && fleetModel.TryGetEscortOffset(ship.ShipId, out offset))
                    {
                        // 位置排布由 Fleet 的内置函数决定，应用层不再自己算等角环。
                        lateral += offset.X;
                        vertical += offset.Y;
                        forward += offset.Z;
                    }
                    else
                    {
                        // 其它 IFleetService 实现没有提供 Fleet 时的兜底，口径与原来一致。
                        double angle = 2.0 * Math.PI * escortIndices[ship.SquadIndex]++ /
                            escortCounts[ship.SquadIndex];
                        lateral += (float)Math.Cos(angle) * 5f;
                        vertical = (float)Math.Sin(angle) * 5f;
                    }
                }
                allies.Add(new FleetEntry
                {
                    ShipId = ship.ShipId, DefinitionId = ship.DefinitionId,
                    Role = ToCombatRole(ship.AssignedRole),
                    SquadIndex = ship.SquadIndex,
                    Spawn = new SpawnPoint(lateral, vertical, forward, 0f, 0f, 0f),
                    AutoFire = isEscort && (fleetModel == null || fleetModel.ShouldEscortAutoFire(ship.ShipId)),
                    Stats = ResolveStats(ship),
                    InheritedHull01 = ship.HullIntegrity01
                });
            }
            var enemies = new List<FleetEntry>();
            for (int j = 0; j < enemyShipIds.Length; j++)
                enemies.Add(new FleetEntry
                {
                    ShipId = enemyShipIds[j], DefinitionId = new ContentId("ship.a_patrol"),
                    Role = CombatSquadRole.Escort,
                    SquadIndex = j % BattleRules.MaxSquads,
                    // 敌舰摆在 +Z 前方 520 km、横向散开，正面朝向玩家；与 1/5 战场同比例。
                    Spawn = new SpawnPoint(-120f + j * 120f, 0f, 520f, 180f, 0f, 0f),
                    Stats = StatsFor("ship.a_patrol"),
                    InheritedHull01 = 1f
                });

            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle." + Guid.NewGuid().ToString("N").Substring(0, 8)),
                MissionId = _activeMissionId,
                OriginSystemId = currentSystem,
                TargetSystemId = targetSystemId ?? currentSystem,
                Allies = allies.ToArray(), Enemies = enemies.ToArray(),
                BattlefieldLayout = "asteroid_belt_01",
                // 半径 700 km、中心 Z=260 km：敌我出生点与陨石生成都落在这个范围内。
                BattlefieldCenterKm = new Vec3(0f, 0f, 260f),
                BattlefieldRadiusKm = 700f,
                Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 300f },
                RandomSeed = 20261122, FixedStep = 1f / 30f
            };
            // 同一个校验器也被 Combat 用，非法输入在进战斗前就拦下。
            var check = BattleRules.ValidateSpec(spec);
            if (!check.Success) throw new InvalidOperationException("生成了非法战斗输入: " + check.Error);
            _activeBattleId = spec.BattleId;
            _s.Combat.Initialize(spec);
            return spec;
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

            // 任务 ID 来自 battle spec，不是门面当时的可变字段；中途切任务不会串奖励。
            var spec = _s.Combat.Spec;
            string missionId = spec != null && !string.IsNullOrEmpty(spec.MissionId)
                ? spec.MissionId : _activeMissionId;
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
                step = _s.Progression.AwardMerit(meritDelta, result.Victory ? "战斗胜利" : "战斗参与");
                if (!step.Success) return step;
                // 晋升纳入结算，不再漏掉。
                step = _s.Progression.EvaluatePromotion();
                if (!step.Success) return step;
                step = _s.Relations.ApplyEffect(new EntityId("player"), new EntityId("npc.aomusi"),
                    RelationKind.Loyalty, result.Victory ? 5 : -5);
                if (!step.Success) return step;

                // 胜利的领域后果：主张交战星系管辖权 + 缴获残骸。都在同一事务内。
                if (result.Victory && spec != null && !spec.TargetSystemId.IsEmpty)
                {
                    step = _s.Navigation.ClaimSystem(spec.TargetSystemId);
                    if (!step.Success) return step;
                    int wreckCount = result.DestroyedEnemyIds != null ? result.DestroyedEnemyIds.Length : 0;
                    if (wreckCount > 0)
                    {
                        step = _s.Economy.Grant(new ResourceAmount
                        { Kind = ResourceKind.Alloy, Amount = wreckCount * 10 }, "战场缴获");
                        if (!step.Success) return step;
                    }
                }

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
                return ApplyStoryEffects(update != null ? update.RequestedEffects : null);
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
                var r = ApplyStoryEffects(decision.RequestedEffects);
                if (!r.Success) return r;
                return _s.Narrative.CommitChoice(choiceId);
            });
        }

        /// <summary>
        /// 唯一的效果执行口。剧情只描述"要发生什么"，应用层负责校验并写入对应模块；
        /// IncrementCounter 是剧情内部占位计数，运行时已在自己的检查点里处理。
        /// </summary>
        private CommandResult ApplyStoryEffects(StoryEffect[] effects)
        {
            foreach (var effect in effects ?? new StoryEffect[0])
            {
                if (effect == null) continue;
                CommandResult r;
                switch (effect.Kind)
                {
                    case "GrantMerit":
                        r = _s.Progression.AwardMerit(effect.Amount, "剧情选项");
                        break;
                    case "GrantResource":
                        r = _s.Economy.Grant(new ResourceAmount
                        { Kind = ResourceKind.Credits, Amount = effect.Amount }, "剧情选项");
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

            int credits = 0;
            if (eco != null && eco.Balances != null)
                foreach (var balance in eco.Balances)
                    if (balance.Kind == ResourceKind.Credits) credits = balance.Amount;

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
                nodeViews.Add(new StarMapNodeView
                {
                    SystemId = node.SystemId, Name = node.Name, Kind = node.Kind,
                    Description = node.Description, Threat = node.Threat, X = node.X, Y = node.Y,
                    Neighbors = node.Neighbors ?? new string[0],
                    IsCurrent = string.Equals(node.SystemId, currentSystem, StringComparison.Ordinal),
                    IsVisited = visited.Contains(node.SystemId)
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
                Merit = merit,
                FleetShips = fleetShips,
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

            return ChooseStoryOption(new StoryChoiceId(mission.StartChoiceId));
        }

        private static int CounterValue(Dictionary<string, int> counters, string id)
        {
            int value;
            return !string.IsNullOrEmpty(id) && counters.TryGetValue(id, out value) ? value : 0;
        }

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
            int credits = 0;
            foreach (var b in eco.Balances) if (b.Kind == ResourceKind.Credits) credits = b.Amount;
            BattleSummary last = _submittedBattles.Count > 0
                ? _submittedBattles[_submittedBattles.Count - 1] : null;
            return new NarrativeFacts
            {
                CurrentSystemId = _s.Navigation.Read().CurrentSystemId,
                RankId = prog.RankId, Credits = credits, Merit = prog.Merit,
                ActiveMissionId = _activeMissionId,
                MissionCompleted = new[] { _submittedBattles.Count > 0 },
                SubmittedBattles = _submittedBattles.ToArray(),
                LastCompletedBattle = last
            };
        }
    }
}
