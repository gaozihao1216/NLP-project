// 战略移动契约：只管位置与移动进度，不管资源扣除和战场内移动。
using System;
using StarPawn.Foundation;

namespace StarPawn.Navigation.Contracts
{
    public sealed class SystemView
    {
        public EntityId SystemId;
        public string Name;
        public bool IsVisited;
        public EntityId[] Neighbors;
    }

    public sealed class NavigationSnapshot
    {
        public EntityId CurrentSystemId;
        public bool IsTravelling;
        public float Progress01;
        public SystemView[] KnownSystems;
    }

    // ---- 星图契约（战略三页 Demo） ----
    // 星图只负责“展示 + 选择入口”，移动/剧情/结算仍由 CampaignFacade 执行。

    public class StarMapNodeDefinition
    {
        public string SystemId;
        public string Name;
        public string Kind;
        public string Description;
        public string Threat;
        /// <summary>旧版归一化布局坐标，仅供无世界坐标的旧配置兜底。</summary>
        public float X;
        public float Y;
        /// <summary>世界坐标（光分）。星图显示 X/Z 的 Y 轴投影，Y 仅表示高度。</summary>
        public float WorldX;
        public float WorldY;
        public float WorldZ;
        /// <summary>恒星光谱类型，如 G2V / K1III / M3V；用于星图星体颜色与尺度。</summary>
        public string StarClass;
        /// <summary>该星系局部副本对应的固定战场布局 ID（content/battlefields）。</summary>
        public string BattlefieldId;
        /// <summary>恒星光照强度，战斗仿真通过 StarMapLightSource 读取。</summary>
        public float Starlight01;
        public string[] Neighbors = new string[0];
    }

    public class StarMapMissionDefinition
    {
        /// <summary>星图任务键，用于点击定位；不等于战斗 missionId。</summary>
        public string Key;
        public string Title;
        public string Category;
        public string Difficulty;
        public string Summary;
        public string Objective;
        public string RewardHint;
        public string MissionId;
        public string StartChoiceId;
        public string TargetSystemId;
        /// <summary>可选：覆盖目标星系节点上的固定副本地图 ID。</summary>
        public string BattlefieldId;
        public string RequiredCounterId;
        public int RequiredCounterValue;
        public int RequiredMerit;
        public string CompletionCounterId;
        public int Order;
        public float MarkerOffsetX;
        public float MarkerOffsetY;
    }

    public sealed class StarMapDefinition
    {
        public string Id;
        public string Title;
        public string Subtitle;
        /// <summary>剧情回到这个节点时切到星图。</summary>
        public string HubNodeId;
        /// <summary>世界星图背景快照的固定种子。</summary>
        public int WorldSeed = 20261222;
        public int WorldStarCount = 1600;
        public StarMapNodeDefinition[] Nodes = new StarMapNodeDefinition[0];
        public StarMapMissionDefinition[] Missions = new StarMapMissionDefinition[0];
    }

    /// <summary>局部副本天体在星系节点周围的归一化 X/Z 投影位置，来自固定战场快照。</summary>
    public sealed class StarMapLocalBodyView
    {
        public string Id;
        public float OffsetX;
        public float OffsetY;
        public float OffsetZ;
        public float Radius01;
    }

    public sealed class StarMapNodeView : StarMapNodeDefinition
    {
        public bool IsCurrent;
        public bool IsVisited;
        public StarMapLocalBodyView[] LocalBodies = new StarMapLocalBodyView[0];
    }

    public sealed class StarMapMissionView : StarMapMissionDefinition
    {
        public bool Available;
        public string Status;
        public string LockHint;
        public int CompletionCount;
    }

    public sealed class StarMapSnapshot
    {
        public string MapId;
        public string Title;
        public string Subtitle;
        public string HubNodeId;
        public EntityId CurrentSystemId;
        public int Credits;
        public int Alloy;
        public int SkillPoints;
        public int Merit;
        public int FleetShips;
        public int WorldSeed;
        public int WorldStarCount;
        public StarMapNodeView[] Nodes = new StarMapNodeView[0];
        public StarMapMissionView[] Missions = new StarMapMissionView[0];
    }

    /// <summary>内容源由 Bootstrap 注入；无 content/ 时使用内置镜像。</summary>
    public interface IStarMapDefinitionSource
    {
        StarMapDefinition Get();
    }

    public interface INavigationService
    {
        NavigationSnapshot Read();
        CommandResult TravelTo(EntityId destination);
        CommandResult AbortTravel();
        /// <summary>战后主张管辖权：已存在则标记已访问，不存在则加入已知星图。</summary>
        CommandResult ClaimSystem(EntityId systemId);
    }
}
