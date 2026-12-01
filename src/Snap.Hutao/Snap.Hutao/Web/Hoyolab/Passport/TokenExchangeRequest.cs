// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Web.Hoyolab.Passport;

internal sealed class TokenExchangeRequest
{
    /// <summary>
    /// Destination token type. 2 = ltoken, 4 = cookie_token.
    /// </summary>
    [JsonPropertyName("dst_token_type")]
    public required int DestinationTokenType { get; init; }

    [JsonPropertyName("src_token")]
    public required TokenWrapper SourceToken { get; init; }

    [JsonPropertyName("mid")]
    public required string Mid { get; init; }
}
