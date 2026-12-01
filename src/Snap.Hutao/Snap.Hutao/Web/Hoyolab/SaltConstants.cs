// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Web.Hoyolab;

/// <summary>
/// Hardcoded DS salt / app_version constants.
/// <para>
/// Official <c>Snap.Hutao.SourceGeneration</c> 1.3.15 pulls these from
/// <c>https://internal.gentle.house/Archive/Salt/Latest</c> at compile time.
/// That archive has been unreachable, and a failed fetch emits invalid
/// <c>Error.g.cs</c> which breaks the build.
/// </para>
/// <para>
/// This file replaces the generated <c>SaltConstants</c>. Pair with local package
/// <c>Snap.Hutao.SourceGeneration</c> 1.3.17-nofetch.1 (no SaltConstantGenerator).
/// Values follow Snap.Hutao.Remastered (CN 2.119.0 / OS 4.20.0).
/// If the remote archive returns and the official generator is restored, remove this
/// file to avoid CS0101 duplicate type.
/// </para>
/// </summary>
internal static class SaltConstants
{
    public const string CNVersion = "2.119.0";

    public const string CNK2 = "24cf11fb14a84f0683e7cadf7c788ba2";

    public const string CNLK2 = "8fb73233f73e200aa1f818b5705d4442";

    public const string OSVersion = "4.20.0";

    public const string OSK2 = "599uqkwc0dlqu3h6epzjzfhgyyrd44ae";

    public const string OSLK2 = "rk4xg2hakoi26nljpr099fv9fck1ah10";
}
