// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Web.Hoyolab.Passport;

internal sealed class TokenGetBySTokenRequest
{
    /// <summary>
    /// Destination token types. 2 = ltoken, 4 = cookie_token.
    /// </summary>
    [JsonPropertyName("dst_token_types")]
    public required int[] DestinationTokenTypes { get; init; }
}
