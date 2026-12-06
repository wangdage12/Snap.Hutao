// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Model.Metadata;
using Snap.Hutao.Model.Metadata.Achievement;
using Snap.Hutao.Model.Metadata.Avatar;
using Snap.Hutao.Model.Metadata.Item;
using Snap.Hutao.Model.Metadata.Monster;
using Snap.Hutao.Model.Metadata.Reliquary;
using Snap.Hutao.Model.Metadata.Tower;
using Snap.Hutao.Model.Metadata.Weapon;
using System.Collections.Immutable;

namespace Snap.Hutao.Service.Metadata;

internal static class MetadataFileStrategies
{
    public static readonly MetadataFileStrategy Achievement = MetadataFileStrategy.Create<Model.Metadata.Achievement.Achievement>("Achievement");
    public static readonly MetadataFileStrategy AchievementGoal = MetadataFileStrategy.Create<AchievementGoal>("AchievementGoal");
    public static readonly MetadataFileStrategy Avatar = MetadataFileStrategy.Create<Avatar>("Avatar", true);
    public static readonly MetadataFileStrategy AvatarCurve = MetadataFileStrategy.Create<GrowCurve>("AvatarCurve");
    public static readonly MetadataFileStrategy AvatarPromote = MetadataFileStrategy.Create<Promote>("AvatarPromote");
    public static readonly MetadataFileStrategy Chapter = MetadataFileStrategy.Create<Chapter>("Chapter");
    public static readonly MetadataFileStrategy Combine = MetadataFileStrategy.Create<Combine>("Combine");
    public static readonly MetadataFileStrategy DisplayItem = MetadataFileStrategy.Create<DisplayItem>("DisplayItem");
    public static readonly MetadataFileStrategy GachaEvent = MetadataFileStrategy.Create<GachaEvent>("GachaEvent");
    public static readonly MetadataFileStrategy HardChallengeSchedule = MetadataFileStrategy.Create<HardChallengeSchedule>("HardChallengeSchedule");
    public static readonly MetadataFileStrategy HyperLinkName = MetadataFileStrategy.Create<HyperLinkName>("HyperLinkName");
    public static readonly MetadataFileStrategy Material = MetadataFileStrategy.Create<Material>("Material");
    public static readonly MetadataFileStrategy Monster = MetadataFileStrategy.Create<Monster>("Monster");
    public static readonly MetadataFileStrategy MonsterCurve = MetadataFileStrategy.Create<GrowCurve>("MonsterCurve");
    public static readonly MetadataFileStrategy ProfilePicture = MetadataFileStrategy.Create<ProfilePicture>("ProfilePicture");
    public static readonly MetadataFileStrategy Reliquary = MetadataFileStrategy.Create<Reliquary>("Reliquary");
    public static readonly MetadataFileStrategy ReliquaryMainAffix = MetadataFileStrategy.Create<ReliquaryMainAffix>("ReliquaryMainAffix");
    public static readonly MetadataFileStrategy ReliquaryMainAffixLevel = MetadataFileStrategy.Create<ReliquaryMainAffixLevel>("ReliquaryMainAffixLevel");
    public static readonly MetadataFileStrategy ReliquarySet = MetadataFileStrategy.Create<ReliquarySet>("ReliquarySet");
    public static readonly MetadataFileStrategy ReliquarySubAffix = MetadataFileStrategy.Create<ReliquarySubAffix>("ReliquarySubAffix");
    public static readonly MetadataFileStrategy RoleCombatSchedule = MetadataFileStrategy.Create<RoleCombatSchedule>("RoleCombatSchedule");
    public static readonly MetadataFileStrategy TowerFloor = MetadataFileStrategy.Create<TowerFloor>("TowerFloor");
    public static readonly MetadataFileStrategy TowerLevel = MetadataFileStrategy.Create<TowerLevel>("TowerLevel");
    public static readonly MetadataFileStrategy TowerSchedule = MetadataFileStrategy.Create<TowerSchedule>("TowerSchedule");
    public static readonly MetadataFileStrategy Weapon = MetadataFileStrategy.Create<Weapon>("Weapon");
    public static readonly MetadataFileStrategy WeaponCurve = MetadataFileStrategy.Create<GrowCurve>("WeaponCurve");
    public static readonly MetadataFileStrategy WeaponPromote = MetadataFileStrategy.Create<Promote>("WeaponPromote");

    public static ImmutableArray<MetadataFileStrategy> All { get; } =
    [
        Achievement, AchievementGoal, Avatar, AvatarCurve, AvatarPromote, Chapter,
        Combine, DisplayItem, GachaEvent, HardChallengeSchedule, HyperLinkName,
        Material, Monster, MonsterCurve, ProfilePicture, Reliquary, ReliquaryMainAffix,
        ReliquaryMainAffixLevel, ReliquarySet, ReliquarySubAffix, RoleCombatSchedule,
        TowerFloor, TowerLevel, TowerSchedule, Weapon, WeaponCurve, WeaponPromote,
    ];
}
