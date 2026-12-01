// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Web.Hoyolab.Passport;

internal sealed class TokenExchangeResult
{
    [JsonPropertyName("token")]
    public TokenWrapper Token { get; set; } = default!;
}
