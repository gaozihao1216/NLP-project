// 真实战斗仿真入口。对外只暴露 ICombatRuntime / IBattleSession，
// 内部按固定顺序驱动一组无状态系统；FakeCombatRuntime 保留给战略流程与契约测试。

using System;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Combat.Domain.Systems;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public sealed class CombatRuntime : ICombatRuntime
    {
        private CombatWorld _w;
        private BattleResult _result;

        /// <summary>待落地的命令。Submit 只入队，Step 开头统一应用——避免「命令中途改状态」破坏确定性。</summary>
        private readonly List<CombatCommand> _pending = new List<CombatCommand>();

        public BattleStartSpec Spec => _w?.Spec;

        public void Initialize(BattleStartSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            var check = BattleRules.ValidateSpec(spec);
            if (!check.Success) throw new ArgumentException(check.Error.ToString(), nameof(spec));

            var w = new CombatWorld
            {
                Spec = spec,
                Clock = new SimClock(0, spec.FixedStep),
                Rng = new DeterministicRandom(spec.RandomSeed)
            };

            foreach (var e in spec.Allies) if (e.IsLaunchable) w.Ships.Add(MakeShip(e, true));
            foreach (var e in spec.Enemies) if (e.IsLaunchable) w.Ships.Add(MakeShip(e, false));

            AsteroidFieldGenerator.Generate(w, spec);
            // 运输舰对齐到航线起点并接管固定航线推进；必须在探测/运行之前建立状态。
            ConvoySystem.Initialize(w);
            // 敌军持续增援：独立随机源与排程状态，未配置增援的关卡不创建。
            EnemyReinforcementSystem.Initialize(w);

            // 编队偏移在布阵后快照：副舰记下相对本分队主舰的位置，整场冻结。
            NavigationSystem.CaptureFormation(w);

            if (spec.ScanAtStart) DetectionSystem.Step(w, silent: true);
            else DetectionSystem.Seed(w);

            _w = w;
            _result = null;
            _pending.Clear();
        }

        internal static CombatShip MakeShip(FleetEntry e, bool ally)
        {
            bool isTransport = ally && e.IsTransport;
            bool isEscort = !isTransport && e.Role == SquadRole.Escort;
            bool playerEscort = ally && isEscort;
            UnitKind unitKind = isTransport ? UnitKind.Transport
                : isEscort ? UnitKind.Escort : UnitKind.Core;
            // 护航舰不开放玩家常规锁定：它主要由僚机 / 副炮路径处理。
            // 运输舰是敌方需要优先攻击的受保护单位，保持常规可锁定。
            LockPermission lockPermission = isEscort
                ? LockPermission.WingmanLockableOnly
                : LockPermission.RegularLockable;
            // 护航舰是副炮平台：结构加厚、不走护盾层；机动改为运动学跟随，推进不耗电。
            var stats = playerEscort ? e.Stats.ForEscortHull() : e.Stats;
            var s = new CombatShip
            {
                Id = e.ShipId,
                DefinitionId = e.DefinitionId,
                IsAlly = ally,
                Role = e.Role,
                SquadIndex = e.SquadIndex,
                UnitKind = unitKind,
                LockPermission = lockPermission,
                AutoFire = isTransport ? false : e.AutoFire,
                IsConvoyTransport = isTransport,
                RouteFollower = ally && (e.FollowRoute || isTransport),
                FreeMovementCost = isTransport,
                Stats = stats,
                SkillCooldownMultiplier = e.SkillCooldownMultiplier > 0f ? e.SkillCooldownMultiplier : 1f,
                Pos = new Vec3(e.Spawn.X, e.Spawn.Y, e.Spawn.Z),
                Attitude = Quat.FromEulerDeg(e.Spawn.Yaw, e.Spawn.Pitch, e.Spawn.Roll),
                // 战损继承就在这里落地：上一场的完整度直接决定本场初始血量。
                Hull = stats.MaxHull * e.InheritedHull01,
                // 缓冲池开局是满的：护盾的「厚度」来自三面 DR，池只负责吸收饱和。
                ShieldBuffer = stats.Overload.BufferCapacity,
                // 能源每舰一份，全舰记账：护航舰与敌舰同样扣电、同样会熄火。
                // 曾经为省算力只模拟主舰，但那样敌舰永远满推，压制结论不可信（T06）。
                Power = PowerAllocation.Balanced,
                Energy = stats.Power.Capacity,
                LockedTargetId = default(EntityId),
                FormationKinematic = isTransport || playerEscort,
                HasShield = !playerEscort
            };
            // 炮座状态（装填计时 + 逐座瞄准）由 ResetTurrets 按属性里的炮座表建；开局全部已装填。
            s.ResetTurrets();
            // 飞行辅助：每场战斗都从 Off/未运行/无原因开始，上一局的残留不许带进来。
            s.ResetAssistState();
            // 导航状态同口径清零（编队偏移由 Initialize 里的 CaptureFormation 快照）。
            s.ResetNavState();
            s.PrevPos = s.Pos;
            return s;
        }

        public CommandResult CheckLock(EntityId shipId, EntityId targetId)
        {
            if (_w == null) return CommandResult.Fail("NOT_INITIALIZED", "战斗未初始化");
            if (_result != null) return CommandResult.Fail("BATTLE_FINISHED", "战斗已结束");
            if (shipId.IsEmpty) return CommandResult.Fail("BAD_SHIP_ID", "锁定命令缺少舰船 ID");
            var self = _w.FindShip(shipId);
            if (self == null) return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + shipId);
            if (targetId.IsEmpty) return CommandResult.Ok();
            var target = _w.FindShip(targetId);
            if (target == null) return CommandResult.Fail("NO_SUCH_TARGET", "没有该目标: " + targetId);
            if (!target.IsAlive) return CommandResult.Fail("TARGET_DEAD", "目标已被击沉: " + targetId);
            if (target.IsAlly == self.IsAlly)
                return CommandResult.Fail("FRIENDLY_TARGET", "不能锁定己方舰船: " + targetId);
            if (target.LockPermission != LockPermission.RegularLockable)
                return CommandResult.Fail("TARGET_NOT_REGULAR_LOCKABLE", "目标不可被常规锁定: " + targetId);
            if (self.IsAlly && !DetectionSystem.CanPlayerLock(_w, targetId))
                return CommandResult.Fail("TARGET_NOT_DETECTED", "目标未被发现或无火控解算: " + targetId);
            float lockRange = self.Stats.GunRangeKm * BattleRules.LockRangeFactor;
            if (Vec3.Distance(self.Pos, target.Pos) > lockRange)
                return CommandResult.Fail("LOCK_OUT_OF_RANGE", "超出锁定距离 " + lockRange.ToString("0") + " km");
            return CommandResult.Ok();
        }

        public CommandResult Submit(CombatCommand command)
        {
            if (_w == null) return CommandResult.Fail("NOT_INITIALIZED", "战斗未初始化");
            if (_result != null) return CommandResult.Fail("BATTLE_FINISHED", "战斗已结束");
            if (command == null) return CommandResult.Fail("NULL_COMMAND", "命令为空");

            // 接管 / 释放技能单位控制权。立即生效，不走入队：按下 V 后同一帧的输入应发往新目标。
            if (command is ControlSkillUnitCommand control)
            {
                if (!control.TakeControl)
                {
                    var current = _w.FindShip(_w.PlayerControlledSkillUnitId);
                    if (current != null) current.PlayerControlled = false;
                    _w.PlayerControlledSkillUnitId = default(EntityId);
                    _w.Emit("SkillUnitControlReleased", current != null ? current.Id : default(EntityId),
                        default(EntityId), "释放僚机控制权，恢复自主 AI");
                    return CommandResult.Ok();
                }

                var target = _w.FindShip(control.ShipId);
                if (target == null || !target.IsAlive)
                    return CommandResult.Fail("NO_SUCH_SHIP", "没有该技能单位: " + control.ShipId);
                if (!SkillUnitSystem.IsSkillUnit(target) || target.UnitKind != UnitKind.Wingman ||
                    !target.SkillIsLeader)
                    return CommandResult.Fail("NOT_WINGMAN_LEADER", "只能接管僚机小队领头机");
                if (FindActiveSkillGroup(target.Id) == null)
                    return CommandResult.Fail("SKILL_UNIT_INACTIVE", "僚机小队不存在或已回收");

                var previous = _w.FindShip(_w.PlayerControlledSkillUnitId);
                if (previous != null) previous.PlayerControlled = false;
                target.PlayerControlled = true;
                // 接管即夺走自主导航权：清掉 AI 写下的航点，否则导航系统会和手动操舵抢控制权。
                if (target.NavActive || target.NavStage != NavStage.None)
                    target.EndNav(NavEndReason.ManualOverride);
                _w.PlayerControlledSkillUnitId = target.Id;
                _w.Emit("SkillUnitControlTaken", target.Id, default(EntityId), "玩家接管僚机领头机");
                return CommandResult.Ok();
            }

            // 技能单位默认由 AI 驱动；只有当前被玩家接管的领头机接受常规输入命令。
            // 任务运输舰由护航航线驱动，玩家不能给它下操舵 / 开火 / 技能命令。
            var addressed = command.ShipId.IsEmpty ? null : _w.FindShip(command.ShipId);
            if (addressed != null && addressed.IsConvoyTransport)
                return CommandResult.Fail("SHIP_NOT_COMMANDABLE", "任务运输舰不接受玩家命令: " + command.ShipId);
            if (SkillUnitSystem.IsSkillUnit(addressed) &&
                addressed.Id != _w.PlayerControlledSkillUnitId)
                return CommandResult.Fail("SKILL_UNIT_NO_COMMAND", "技能单位不接受玩家命令: " + command.ShipId);

            if (command is DeploySkillUnitCommand deploy)
            {
                var check = SkillUnitSystem.ValidateDeploy(_w, deploy.ShipId, deploy.DefinitionId,
                    deploy.TargetX, deploy.TargetY, deploy.TargetZ);
                if (!check.Success) return check;
            }
            else if (command is HelmCommand helm)
            {
                var check = BattleRules.ValidateHelm(helm);
                if (!check.Success) return check;
                if (_w.FindShip(helm.ShipId) == null)
                    return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + helm.ShipId);
            }
            else if (command is PowerAllocationCommand power)
            {
                var check = BattleRules.ValidatePower(power);
                if (!check.Success) return check;
                if (_w.FindShip(power.ShipId) == null)
                    return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + power.ShipId);
            }
            else if (command is LockTargetCommand lockCmd)
            {
                var check = CheckLock(lockCmd.ShipId, lockCmd.TargetId);
                if (!check.Success) return check;
            }
            else if (command is FireCommand || command is AimCommand)
            {
                if (_w.FindShip(command.ShipId) == null)
                    return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + command.ShipId);
            }
            else if (command is EscortSlotCommand slotCmd)
            {
                var ship = _w.FindShip(slotCmd.ShipId);
                if (ship == null) return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + slotCmd.ShipId);
                if (!ship.IsAlive) return CommandResult.Fail("SHIP_DEAD", "舰船已被击沉: " + slotCmd.ShipId);
                if (float.IsNaN(slotCmd.OffsetX) || float.IsInfinity(slotCmd.OffsetX) ||
                    float.IsNaN(slotCmd.OffsetY) || float.IsInfinity(slotCmd.OffsetY) ||
                    float.IsNaN(slotCmd.OffsetZ) || float.IsInfinity(slotCmd.OffsetZ))
                    return CommandResult.Fail("BAD_SLOT_OFFSET", "护航舰槽位坐标必须是有限值");
            }
            else if (command is ActivateCountermeasureCommand counter)
            {
                CountermeasureDefinition ignored;
                var check = CountermeasureSystem.ValidateActivate(_w, counter.ShipId,
                    counter.DefinitionId, out ignored);
                if (!check.Success) return check;
            }
            else if (command is SetSensorModeCommand sensor)
            {
                var ship = _w.FindShip(sensor.ShipId);
                if (ship == null) return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + sensor.ShipId);
                if (!ship.IsAlive) return CommandResult.Fail("SHIP_DEAD", "舰船已被击沉: " + sensor.ShipId);
                if (sensor.Mode != SensorMode.Normal && sensor.Mode != SensorMode.Active)
                    return CommandResult.Fail("BAD_SENSOR_MODE", "未知传感器模式: " + (int)sensor.Mode);
            }
            else if (command is AssistCommand assist)
            {
                // 飞行辅助命令。检查顺序与其它命令一致：先认船，再看船还能不能接受命令，
                // 最后才看模式本身合不合法。
                if (assist.ShipId.IsEmpty)
                    return CommandResult.Fail("BAD_SHIP_ID", "辅助命令缺少舰船 ID");
                var ship = _w.FindShip(assist.ShipId);
                if (ship == null)
                    return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + assist.ShipId);
                if (!ship.IsAlive)
                    return CommandResult.Fail("SHIP_DEAD", "舰船已被击沉: " + assist.ShipId);
                // 非法枚举值直接拒绝，不静默当成 Off——那会让玩家以为辅助开上了。
                if (!BattleRules.IsValidAssistMode(assist.Mode))
                    return CommandResult.Fail("BAD_ASSIST_MODE", "未知的辅助模式: " + (int)assist.Mode);
            }
            else if (command is SquadNavigationCommand navCmd)
            {
                // 分队导航：分队存在、有存活主舰、目标坐标合法。主舰是唯一的到达执行者。
                var flagship = FindSquadFlagship(navCmd.SquadIndex);
                if (flagship == null)
                    return CommandResult.Fail("NAV_NO_SUCH_SQUAD",
                        "分队 " + navCmd.SquadIndex + " 不存在、无存活成员或没有存活主舰");
                var targetCheck = BattleRules.ValidateNavTarget(
                    navCmd.TargetX, navCmd.TargetY, navCmd.TargetZ,
                    _w.Spec.BattlefieldCenterKm, _w.Spec.BattlefieldRadiusKm);
                if (!targetCheck.Success) return targetCheck;
            }
            else if (command is SquadCancelNavigationCommand cancelCmd)
            {
                if (cancelCmd.SquadIndex < 0 || cancelCmd.SquadIndex >= BattleRules.MaxSquads)
                    return CommandResult.Fail("NAV_NO_SUCH_SQUAD",
                        "分队序号越界: " + cancelCmd.SquadIndex);
                // 没有任务时取消是空操作，与 AssistCommand.Off 同口径，不报错。
            }
            else
            {
                return CommandResult.Fail("UNSUPPORTED_COMMAND", "暂不支持该命令: " + command.GetType().Name);
            }

            _pending.Add(command);
            return CommandResult.Ok();
        }

        public void Step()
        {
            if (_w == null || _result != null) return;
            float dt = _w.Dt;
            if (dt <= 0f) return;

            // 1. 角速度输入按 tick 归零：操舵是「按住期间有效」，不是粘滞状态。
            //    档位（ThrustSetpoint）与飞控开关（FlightAssist）反过来是粘滞的，不清。
            for (int i = 0; i < _w.Ships.Count; i++)
                _w.Ships[i].AngularInput = Vec3.Zero;

            // 2. 收齐「这一 tick 打算怎么飞、打不打」的意图，玩家与 AI 走同一条路。
            //    AI 必须排在能源之前：它写下的 AngularInput 与 ThrustSetpoint 就是这一 tick 的
            //    真实输入。排到能源之后，AI 的三轴操舵会在能源眼里恒为零（主动转向不扣电），
            //    推力则按上一帧档位计费——玩家和 AI 受的约束就不一样了。
            ApplyPendingCommands();
            // 对抗措施：推进诱饵寿命；电磁干扰状态由 DetectSystem 在同 tick 直接读取。
            CountermeasureSystem.Step(_w, dt);
            // 技能单位小队：先处理寿命 / 释放舰死亡回收，再让领头舰写导航意图。
            SkillUnitSystem.Step(_w, dt);
            SimpleEnemyController.Step(_w);
            // 僚机 AI 只写导航 / 锁定 / 开火意图，随后进入 Assist / Navigation 与输入合成链。
            SkillUnitControlSystem.Step(_w);

            // 2b. 飞行辅助系统的接入点。
            //     位置必须在「玩家与 AI 意图都收齐之后、能源结算之前」：
            //       · 排在意图之后，辅助才知道玩家的操舵与 AI 的意图，不会各写各的；
            //       · 排在能源之前，辅助生成的转向与推力才会被能源系统看见并计费——
            //         排到能源之后，辅助就等于白用（这正是 AI 意图曾经踩过的坑）。
            //     本步 AssistSystem.Step 按模式给出目标方向、目标角速度与推力档位：
            //     AlignVelocity 压零推力只转姿态，Brake 先转向反速度方向再正向减速。
            AssistSystem.Step(_w, dt);

            // 2b'. 分队导航：紧跟辅助之后。对有任务的舰先 ApplyMode(Off) 结束辅助，
            //     再写同一组自动朝向字段与推力档位——主舰跑到达链，副舰做编队保持。
            //     排在能源之前的原因与辅助完全相同：导航的推力与操舵必须被计费。
            NavigationSystem.Step(_w, dt);

            // 2c. 合成「本 tick 真正生效的操舵意图」：命令输入 + 自动朝向 + 飞控回正。
            //     必须排在能源之前、Movement 之前——能源按它计费，运动按它积分，
            //     两边读同一份，不会出现「转了没扣电」。回正分量也在这里生成，
            //     所以只有这一处能产生反向操舵，不会与自动朝向重复对冲。
            MovementSystem.ResolveAppliedInput(_w, dt);

            // 3. 能源按上面收齐的档位与操舵输入扣电；耗尽则推进归零。
            //    必须排在 Movement 之前，让物理读到的是已经过能源约束的档位。
            PowerSystem.Step(_w, dt);

            // 3b. 护盾：剪过载窗口、处理破盾恢复、延迟回充。必须排在伤害结算之前，
            //     否则同一 tick 先被打再回充，玩家会看到「刚回的那点又没了」。
            ShieldSystem.Step(_w, dt);

            // 4. 物理与武器，顺序固定。
            //    Targeting 紧跟 Movement：位置/速度是本 tick 最新的，解出的提前量才不回退一帧。
            MovementSystem.Step(_w, dt);
            // 4a. 护航运输舰沿固定航线推进：位于 Movement 之后、碰撞与探测之前，
            //     保留 PrevPos→Pos 的真实位移段，扫掠碰撞与命中判定不会漏帧。
            ConvoySystem.Step(_w, dt);
            // 4b. 舰-陨石碰撞：运动线段（PrevPos→Pos 恰是本 tick 位移）扫掠 + 简化响应。
            //     必须紧跟 Movement：位置刚积分完、PrevPos 还没被下一 tick 覆盖；
            //     排在 Targeting 之前，命中判定与解算提前量用的都是修正后的位置。
            //     对所有控制来源一视同仁：手动操舵、敌舰 AI、导航避让失败撞同样的墙。
            AsteroidCollisionSystem.Step(_w);
            // 视野：位置与姿态已是本 tick 最新值，越早算完，锁定与副炮同 tick 就能用到。
            DetectionSystem.Step(_w);
            TargetingSystem.Step(_w);
            // 护航舰副炮：只写瞄准与开火请求，和玩家走同一条开火通道；
            // 不转船、不改推力，位置仍由 NavigationSystem 的编队保持决定。
            EscortAutoFireSystem.Step(_w);
            WeaponSystem.Step(_w, dt);
            ProjectileSystem.Step(_w, dt);
            DamageSystem.Step(_w, dt);
            // 任意技能单位成员阵亡就整队回收，避免留下半队和错误的战损回写。
            SkillUnitSystem.ClearDestroyedShips(_w);
            // 击沉的舰：活动中的飞行辅助随舰结束（结束原因 = 阵亡）。
            // 必须排在 ObjectiveSystem 之前：全舰覆灭时战斗同时结束，
            // 那样结束原因会被记成「战斗结束」，就分不清「辅助是被打死的」还是「仗打完了」。
            AssistSystem.ClearDestroyedShips(_w);
            // 导航同口径：舰沉任务结束（原因 = 阵亡）；主舰阵亡的分队，副舰编队保持一并结束。
            NavigationSystem.ClearDestroyedShips(_w);
            // 敌军增援：在阵亡清理之后、胜负判定之前补员；低于目标数后按随机延迟逐艘入场。
            EnemyReinforcementSystem.Step(_w, dt);
            ObjectiveSystem.Step(_w, dt);

            _w.Clock = _w.Clock.Advance();

            if (_w.Phase != BattlePhase.Running && _result == null)
                _result = ObjectiveSystem.BuildResult(_w);
        }

        /// <summary>
        /// 测试与编辑器钩子：在指定世界坐标放一块陨石（半径 km）。
        /// 陨石场生成器沿交战走廊布石、刻意避开中心线，而导航避让的验收需要
        /// 「石头恰好挡在航线上」的可控场景——冒烟测试与地图编辑器都走这里。
        /// 战斗初始化之后才可调用；ID 走世界串行号，保持确定性。
        /// </summary>
        public void PlaceObstacle(float x, float y, float z, float radiusKm)
        {
            if (_w == null) return;
            float hull = Obstacle.HullForRadius(radiusKm);
            _w.Rocks.Add(new Obstacle
            {
                Id = new EntityId(_w.NextObstacleId()),
                Pos = new Vec3(x, y, z),
                RadiusKm = radiusKm, InitialHull = hull, Hull = hull
            });
        }

        private void ApplyPendingCommands()
        {
            for (int i = 0; i < _pending.Count; i++)
            {
                var cmd = _pending[i];

                if (cmd is DeploySkillUnitCommand deploy)
                {
                    var check = SkillUnitSystem.ValidateDeploy(_w, deploy.ShipId, deploy.DefinitionId,
                        deploy.TargetX, deploy.TargetY, deploy.TargetZ);
                    if (check.Success)
                        SkillUnitSystem.Deploy(_w, deploy.ShipId, deploy.DefinitionId,
                            deploy.TargetX, deploy.TargetY, deploy.TargetZ);
                    continue;
                }

                // 分队命令按 SquadIndex 寻址，不走基类的 ShipId 守卫。
                // 主舰是命令落地时才查的：入队到落地之间主舰可能被击沉，落空即静默跳过。
                if (cmd is SquadNavigationCommand navCmd)
                {
                    var flagship = FindSquadFlagship(navCmd.SquadIndex);
                    if (flagship == null) continue;

                    // 导航接管：先结束辅助模式，避免两个状态机同一 tick 抢推力。
                    if (flagship.AssistMode != AssistMode.Off)
                        AssistSystem.ApplyMode(flagship, AssistMode.Off);

                    flagship.NavActive = true;
                    flagship.NavTargetKm = new Vec3(navCmd.TargetX, navCmd.TargetY, navCmd.TargetZ);
                    flagship.NavStage = NavStage.Turning;
                    flagship.NavEndReason = NavEndReason.None;
                    flagship.NavResultVersion++;
                    _w.Emit("NavStarted", flagship.Id, default(EntityId),
                        "分队 " + navCmd.SquadIndex + " 导航：目标 (" +
                        navCmd.TargetX.ToString("0") + ", " + navCmd.TargetY.ToString("0") + ", " +
                        navCmd.TargetZ.ToString("0") + ")");
                    continue;
                }
                if (cmd is SquadCancelNavigationCommand cancelCmd)
                {
                    var flagship = FindSquadFlagship(cancelCmd.SquadIndex);
                    if (flagship == null || (!flagship.NavActive && flagship.NavStage == NavStage.None))
                        continue; // 本来就没有任务：取消是空操作，不覆盖上次的结果

                    var reason = cancelCmd.ManualOverride
                        ? NavEndReason.ManualOverride
                        : NavEndReason.Cancelled;
                    flagship.EndNav(reason);
                    _w.Emit("NavCancelled", flagship.Id, default(EntityId),
                        "分队 " + cancelCmd.SquadIndex + " 导航取消（" + reason + "）");
                    continue;
                }

                var ship = _w.FindShip(cmd.ShipId);
                if (ship == null || !ship.IsAlive) continue;

                if (cmd is ActivateCountermeasureCommand counter)
                {
                    CountermeasureDefinition definition;
                    var check = CountermeasureSystem.ValidateActivate(_w, counter.ShipId,
                        counter.DefinitionId, out definition);
                    if (check.Success)
                        CountermeasureSystem.Activate(_w, ship, definition);
                    continue;
                }
                if (cmd is SetSensorModeCommand sensor)
                {
                    ship.SensorMode = sensor.Mode;
                    _w.Emit("SensorModeChanged", ship.Id, default(EntityId),
                        sensor.Mode == SensorMode.Active ? "主动探测开启" : "主动探测关闭");
                    continue;
                }

                if (cmd is HelmCommand helm)
                {
                    ship.ThrustSetpoint = Clamp(helm.Thrust, BattleRules.MinThrust, BattleRules.MaxThrust);
                    ship.AngularInput = new Vec3(
                        Clamp(helm.Pitch, -1f, 1f),
                        Clamp(helm.Yaw, -1f, 1f),
                        Clamp(helm.Roll, -1f, 1f));
                    ship.FlightAssist = helm.FlightAssist;
                }
                else if (cmd is AimCommand aim)
                {
                    ship.AimPoint = new Vec3(aim.WorldX, aim.WorldY, aim.WorldZ);
                    ship.HasAim = true;
                    ship.AimUsesLead = false;
                }
                else if (cmd is FireCommand fire)
                {
                    ship.FireRequested = true;
                    ship.FireOnlyKind = fire.OnlyKind;
                }
                else if (cmd is EscortSlotCommand slot)
                {
                    // 编队保持每 tick 都从这个局部偏移算世界目标点，不需要额外状态机。
                    ship.NavFormationOffsetKm = new Vec3(slot.OffsetX, slot.OffsetY, slot.OffsetZ);
                    // 切档/换位时清掉上一次避障与到达状态，避免旧状态把新槽位绕开。
                    ship.NavAvoidActive = false;
                    ship.NavBlocked = false;
                    ship.NavAvoidObstacleId = default(EntityId);
                    ship.NavStage = NavStage.Arrived;
                }
                else if (cmd is PowerAllocationCommand power)
                {
                    // 能源分配是每舰自己的，不是全队共用一条口令。
                    ship.Power = new PowerAllocation
                    {
                        Propulsion = power.Propulsion,
                        Shield = power.Shield,
                        Weapons = power.Weapons,
                        Preset = power.Preset
                    };
                }
                else if (cmd is LockTargetCommand lockCmd)
                {
                    if (lockCmd.TargetId.IsEmpty)
                    {
                        ship.LockedTargetId = default(EntityId);
                        ship.HasAim = false;
                        ship.AimUsesLead = false;
                        _w.Emit("LockCleared", ship.Id, default(EntityId), "解除锁定");
                    }
                    else
                    {
                        ship.LockedTargetId = lockCmd.TargetId;
                        // 瞄准点本 tick 就能用：不必等 TargetingSystem 下一轮。
                        var target = _w.FindShip(lockCmd.TargetId);
                        if (target != null)
                        {
                            ship.AimPoint = target.Pos;
                            ship.HasAim = true;
                            ship.AimUsesLead = false; // 锁定当帧先给当前位置，下一帧 TargetingSystem 换成提前量。
                            _w.Emit("Locked", ship.Id, target.Id,
                                "距离 " + Vec3.Distance(ship.Pos, target.Pos).ToString("0") + " km");
                        }
                    }
                }
                else if (cmd is AssistCommand assist)
                {
                    // 循环开头已经查过「舰还在不在、还活着没有」：命令入队到落地之间
                    // 舰可能被击沉，这一条就不该再让它改变状态。
                    // 同一批里的多条辅助命令按提交顺序依次生效，后一条覆盖前一条。
                    AssistSystem.ApplyMode(ship, assist.Mode);
                }
            }
            _pending.Clear();
        }

        private static float Clamp(float v, float min, float max)
            => v < min ? min : (v > max ? max : v);

        /// <summary>按领头机 ID 找当前仍在场的技能单位小队。</summary>
        private SkillUnitGroup FindActiveSkillGroup(EntityId leaderId)
        {
            for (int i = 0; i < _w.SkillGroups.Count; i++)
            {
                var g = _w.SkillGroups[i];
                if (g.Active && g.LeaderId == leaderId) return g;
            }
            return null;
        }

        /// <summary>分队主舰：同分队、存活、Flagship 角色的我方舰。找不到返回 null。</summary>
        private CombatShip FindSquadFlagship(int squadIndex)
        {
            if (squadIndex < 0 || squadIndex >= BattleRules.MaxSquads) return null;
            for (int i = 0; i < _w.Ships.Count; i++)
            {
                var s = _w.Ships[i];
                if (s.IsAlly && s.IsAlive && s.SquadIndex == squadIndex &&
                    s.Role == SquadRole.Flagship)
                    return s;
            }
            return null;
        }

        public BattleSnapshot ReadSnapshot()
        {
            if (_w == null) return null;
            var ships = new ShipSnapshot[_w.Ships.Count];
            var contacts = new List<PlayerContactSnapshot>();
            var skills = new List<ShipSkillSnapshot>();
            for (int i = 0; i < ships.Length; i++)
            {
                var s = _w.Ships[i];
                float yaw, pitch, roll;
                s.Attitude.ToEulerDeg(out yaw, out pitch, out roll);

                var visibility = VisibilityState.Detected;
                bool canLock = true, hasHealth = true;
                var detectedBy = DetectionChannel.None;
                Vec3 lastKnown = s.IsAlly ? s.Pos : Vec3.Zero;
                if (!s.IsAlly)
                {
                    var record = DetectionSystem.TryGetRecord(_w, s.Id, true);
                    if (record == null)
                    {
                        visibility = VisibilityState.Unknown;
                        canLock = false;
                        hasHealth = false;
                    }
                    else
                    {
                        visibility = record.State;
                        canLock = record.State == VisibilityState.Detected && record.CanLockThisTick;
                        hasHealth = record.State == VisibilityState.Detected;
                        detectedBy = record.DetectedBy;
                        lastKnown = record.LastKnownPosition;
                        if (s.IsAlive && visibility != VisibilityState.Unknown)
                        {
                            bool detected = visibility == VisibilityState.Detected;
                            contacts.Add(new PlayerContactSnapshot(s.Id, visibility, lastKnown,
                                detected && canLock ? s.DefinitionId : default(ContentId), detectedBy,
                                canLock, s.LockPermission == LockPermission.RegularLockable,
                                hasHealth ? s.Health01 : (float?)null, detected ? (float?)null : record.LastLostTime));
                        }
                    }
                }

                if (s.IsAlly && s.IsAlive && (!SkillUnitSystem.IsSkillUnit(s) || s.PlayerControlled))
                {
                    CountermeasureSystem.AddSkillAvailability(_w, s, skills);
                    SkillUnitSystem.AddSkillAvailability(_w, s, skills);
                }

                // 可见性只说明传感器看到目标；锁定权限独立，不可常规锁定的单位快照必须报 false。
                if (s.LockPermission != LockPermission.RegularLockable) canLock = false;

                ships[i] = new ShipSnapshot
                {
                    ShipId = s.Id,
                    DefinitionId = s.DefinitionId,
                    IsAlly = s.IsAlly,
                    Role = s.Role,
                    UnitKind = s.UnitKind,
                    LockPermission = s.LockPermission,
                    SkillGroupId = s.SkillGroupId,
                    SkillUnitIndex = s.SkillUnitIndex,
                    SkillIsLeader = s.SkillIsLeader,
                    PlayerControlled = s.PlayerControlled,
                    FormationKinematic = s.FormationKinematic,
                    SensorMode = s.SensorMode,
                    SquadIndex = s.SquadIndex,
                    X = s.Pos.X, Y = s.Pos.Y, Z = s.Pos.Z,
                    Yaw = yaw, Pitch = pitch, Roll = roll,
                    Vx = s.Velocity.X, Vy = s.Velocity.Y, Vz = s.Velocity.Z,
                    PitchRate = s.AngularVelocity.X,
                    YawRate = s.AngularVelocity.Y,
                    RollRate = s.AngularVelocity.Z,
                    Speed = s.Velocity.Length,
                    Health01 = s.Health01,
                    Hull = s.Hull,
                    MaxHull = s.Stats.MaxHull,
                    MaxSpeedKps = s.Stats.MaxSpeedKps,
                    PowerShield = s.Power.Shield,
                    PowerWeapons = s.Power.Weapons,
                    PowerPropulsion = s.Power.Propulsion,
                    IsAlive = s.IsAlive,
                    Reload01 = s.Reload01,
                    TurretCount = s.Stats.Turrets.Length,
                    TurretsLoaded = s.TurretsLoaded,
                    TurretsInArc = s.TurretsInArc,
                    Turrets = BuildTurretSnapshots(s),
                    Buffer01 = s.Buffer01,
                    HasShield = s.HasShield,
                    ShieldBroken = s.ShieldBroken,
                    FaceDrFront = ShieldSystem.EffectiveDr(_w, s, ShieldFace.Front),
                    FaceDrSide = ShieldSystem.EffectiveDr(_w, s, ShieldFace.Side),
                    FaceDrRear = ShieldSystem.EffectiveDr(_w, s, ShieldFace.Rear),
                    PowerMode = s.Power.Preset,
                    Energy01 = s.Energy01,
                    PropulsionLocked = s.PropulsionLocked,
                    ThrustSetpoint = s.ThrustSetpoint,
                    LockedTargetId = s.LockedTargetId,
                    AimX = s.AimPoint.X,
                    AimY = s.AimPoint.Y,
                    AimZ = s.AimPoint.Z,
                    HasAim = s.HasAim,
                    AimUsesLead = s.AimUsesLead,
                    Visibility = visibility,
                    CanLock = canLock,
                    HasHealthInfo = hasHealth,
                    DetectedBy = detectedBy,
                    LastKnownX = lastKnown.X, LastKnownY = lastKnown.Y, LastKnownZ = lastKnown.Z,
                    // 飞行辅助：权威状态直接从 CombatShip 搬过来，表现层读这三个字段即可。
                    AssistMode = s.AssistMode,
                    AssistStage = s.AssistStage,
                    AssistResultVersion = s.AssistResultVersion,
                    AssistEndReason = s.AssistEndReason,
                    NavBlocked = s.NavBlocked,
                    // 热标记：敌舰仅在已发现时公开，避免通过快照泄露未观测目标的状态。
                    HeatMarkStrength = (s.IsAlly || visibility == VisibilityState.Detected)
                        ? (s.HeatMarkUntil >= _w.Clock.Seconds ? s.HeatMarkStrength : 0f) : 0f,
                    HeatMarkRemainingSeconds = (s.IsAlly || visibility == VisibilityState.Detected)
                        ? Math.Max(0f, s.HeatMarkUntil - _w.Clock.Seconds) : 0f,
                    // 分队导航：同口径搬运。副舰的编队保持点每 tick 更新，HUD 可画队形目标。
                    HasNavTarget = s.NavActive,
                    NavTargetX = s.NavTargetKm.X,
                    NavTargetY = s.NavTargetKm.Y,
                    NavTargetZ = s.NavTargetKm.Z,
                    NavStage = s.NavStage,
                    NavEndReason = s.NavEndReason,
                    NavResultVersion = s.NavResultVersion
                };
                if (!s.IsAlly && visibility != VisibilityState.Detected)
                {
                    // 非 Detected 不向表现层泄露真实位置；战术地图只消费 LastKnown 残影。
                    ships[i].X = lastKnown.X; ships[i].Y = lastKnown.Y; ships[i].Z = lastKnown.Z;
                    ships[i].Vx = 0f; ships[i].Vy = 0f; ships[i].Vz = 0f;
                    ships[i].Speed = 0f;
                }
            }

            int shellCount = 0;
            for (int i = 0; i < _w.Shells.Count; i++) if (_w.Shells[i].Alive) shellCount++;
            var shells = new ProjectileSnapshot[shellCount];
            int k = 0;
            for (int i = 0; i < _w.Shells.Count; i++)
            {
                var p = _w.Shells[i];
                if (!p.Alive) continue;
                shells[k++] = new ProjectileSnapshot
                {
                    ProjectileId = p.Id, X = p.Pos.X, Y = p.Pos.Y, Z = p.Pos.Z,
                    Guided = p.Guided, HomingActive = p.HomingActive, Decoyed = p.Decoyed, TargetId = p.TargetId
                };
            }

            var rocks = new ObstacleSnapshot[_w.Rocks.Count];
            for (int i = 0; i < rocks.Length; i++)
            {
                var o = _w.Rocks[i];
                rocks[i] = new ObstacleSnapshot
                {
                    ObstacleId = o.Id,
                    X = o.Pos.X, Y = o.Pos.Y, Z = o.Pos.Z,
                    RadiusKm = o.RadiusKm,
                    Health01 = o.InitialHull > 0f ? o.Hull / o.InitialHull : 0f,
                    IsAlive = o.IsAlive
                };
            }

            return new BattleSnapshot
            {
                Clock = _w.Clock,
                BattlefieldCenterKm = _w.Spec.BattlefieldCenterKm,
                BattlefieldRadiusKm = _w.Spec.BattlefieldRadiusKm,
                Ships = ships,
                PlayerContacts = contacts.ToArray(),
                ShipSkills = skills.ToArray(),
                ControlledWingmanId = _w.PlayerControlledSkillUnitId,
                AvailableWingmanLeaderId = SkillUnitSystem.AvailableWingmanLeader(_w),
                Projectiles = shells,
                Obstacles = rocks,
                SkillUnits = SkillUnitSystem.BuildSnapshots(_w),
                Countermeasures = CountermeasureSystem.BuildSnapshots(_w),
                HeatFlares = CountermeasureSystem.BuildFlareSnapshots(_w),
                Phase = _w.Phase,
                Convoy = ConvoySystem.BuildSnapshot(_w)
            };
        }

        /// <summary>
        /// 把内部逐座状态搬成对外快照。方向从世界转回舰体坐标：视觉炮塔是舰体子物体，
        /// 表现层拿到就能直接设 localRotation，舰体转向时炮塔自动跟着走。
        /// </summary>
        private static TurretSnapshot[] BuildTurretSnapshots(CombatShip s)
        {
            var defs = s.Stats.Turrets;
            var arr = new TurretSnapshot[defs.Length];
            for (int t = 0; t < defs.Length; t++)
            {
                var def = defs[t];
                float reload = s.TurretReload != null && t < s.TurretReload.Length ? s.TurretReload[t] : 0f;
                var aim = s.TurretAims != null && t < s.TurretAims.Length
                    ? s.TurretAims[t] : default(TurretAim);

                // 还没解过瞄（开局第一帧、或刚 ResetTurrets）时给舰首朝向，别把零向量交给表现层。
                Vec3 worldDir = aim.Dir.SqrLength > 1e-8f ? aim.Dir : s.Attitude.Forward;

                arr[t] = new TurretSnapshot
                {
                    TurretId = def.Id,
                    Kind = def.Kind,
                    MountLocal = def.MountLocal,
                    Reload01 = s.TurretReloadProgress(t),
                    Charge01 = def.Kind == WeaponKind.Beam && s.TurretCharges != null
                        ? s.TurretCharges[t].Elapsed / def.ChargeSeconds : 0f,
                    RequiresLock = aim.RequiresLock || (def.Kind == WeaponKind.Beam && !s.HasLock && s.AutoFireTargetId.IsEmpty),
                    Obstructed = aim.Obstructed,
                    HasShotEnergy = s.Energy >= s.Stats.Power.WeaponDrainPerShot,
                    Loaded = reload <= 0f,
                    HasAim = aim.HasAim,
                    AimLocalDir = s.Attitude.Conjugate.Rotate(worldDir),
                    AimDistanceKm = aim.HasAim ? aim.DistKm : 0f,
                    InArc = aim.InArc,
                    CanFire = reload <= 0f && aim.CanAttempt
                };
            }
            return arr;
        }

        public BattleEvent[] DrainEvents()
        {
            if (_w == null) return new BattleEvent[0];
            var r = _w.Events.ToArray();
            _w.Events.Clear();
            return r;
        }

        /// <summary>深拷贝，避免调用方改了结果数组再拿去结算。</summary>
        public bool TryGetResult(out BattleResult result)
        {
            if (_result == null) { result = null; return false; }
            result = ObjectiveSystem.CloneResult(_result);
            return true;
        }
    }
}
