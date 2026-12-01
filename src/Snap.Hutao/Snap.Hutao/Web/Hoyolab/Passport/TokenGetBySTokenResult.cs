// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Web.Hoyolab.Passport;

internal sealed class TokenGetBySTokenResult
{
    [JsonPropertyName("tokens")]
    public List<TokenWrapper> Tokens { get; set; } = default!;

    [JsonPropertyName("user_info")]
    public UserInformation? UserInfo { get; set; }
}
