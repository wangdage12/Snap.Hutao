// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Microsoft.Web.WebView2.Core;
using Snap.Hutao.Web.Hoyolab.Passport;
using System.Text;

namespace Snap.Hutao.Web.Hoyolab;

internal sealed partial class Cookie
{
    private readonly SortedDictionary<string, string> inner;

    public Cookie()
        : this([])
    {
    }

    public Cookie(SortedDictionary<string, string> dict)
    {
        inner = dict;
    }

    public string this[string key]
    {
        get => inner[key];
        set => inner[key] = value;
    }

    public static Cookie Parse(string cookieString)
    {
        SortedDictionary<string, string> cookieMap = [];
        cookieString = cookieString.Replace(" ", string.Empty, StringComparison.Ordinal);
        string[] values = cookieString.Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (string[] parts in values.Select(c => c.Split('=', 2)))
        {
            string name = parts[0].Trim();
            string value = parts.Length == 1 ? string.Empty : parts[1].Trim();
            cookieMap.TryAdd(name, value);
        }

        return new(cookieMap);
    }

    public static Cookie FromCoreWebView2Cookies(IReadOnlyList<CoreWebView2Cookie> webView2Cookies)
    {
        SortedDictionary<string, string> cookieMap = [];

        foreach (CoreWebView2Cookie cookie in webView2Cookies)
        {
            cookieMap.TryAdd(cookie.Name, cookie.Value);
        }

        return new(cookieMap);
    }

    public static Cookie FromLoginResult(LoginResult? loginResult)
    {
        if (loginResult is null)
        {
            return new();
        }

        SortedDictionary<string, string> cookieMap = new();
        if (loginResult.UserInfo is not null)
        {
            cookieMap.TryAdd(STUID, loginResult.UserInfo.Aid);
            cookieMap.TryAdd(MID, loginResult.UserInfo.Mid);
        }

        if (loginResult.Token is not null)
        {
            cookieMap.TryAdd(STOKEN, loginResult.Token.Token);
        }

        return new(cookieMap);
    }

    public static Cookie FromQrLoginResult(QrLoginResult? qrLoginResult)
    {
        if (qrLoginResult is null)
        {
            return new();
        }

        SortedDictionary<string, string> cookieMap = new()
        {
            [STUID] = qrLoginResult.UserInfo.Aid,
            [STOKEN] = qrLoginResult.Tokens.Single(token => token.TokenType is 1).Token,
            [MID] = qrLoginResult.UserInfo.Mid,
        };

        return new(cookieMap);
    }

    public static Cookie FromSToken(string stuid, string stoken)
    {
        SortedDictionary<string, string> cookieMap = new()
        {
            [STUID] = stuid,
            [STOKEN] = stoken,
        };

        return new(cookieMap);
    }

    /// <summary>
    /// Build cookie_token cookie. V2 tokens also write v1 aliases with the same value,
    /// matching miHoYo App CookieTokenPresenter behavior.
    /// </summary>
    public static Cookie FromCookieToken(string aid, string? mid, string cookieToken)
    {
        SortedDictionary<string, string> cookieMap = new()
        {
            [ACCOUNT_ID] = aid,
            [COOKIE_TOKEN] = cookieToken,
        };

        if (cookieToken.StartsWith("v2_", StringComparison.Ordinal))
        {
            cookieMap[ACCOUNT_ID_V2] = aid;
            cookieMap[COOKIE_TOKEN_V2] = cookieToken;
            if (!string.IsNullOrEmpty(mid))
            {
                cookieMap[ACCOUNT_MID_V2] = mid;
            }
        }

        return new(cookieMap);
    }

    /// <summary>
    /// Build ltoken cookie. V2 tokens also write v1 aliases with the same value.
    /// </summary>
    public static Cookie FromLToken(string aid, string? mid, string lToken)
    {
        SortedDictionary<string, string> cookieMap = new()
        {
            [LTUID] = aid,
            [LTOKEN] = lToken,
        };

        if (lToken.StartsWith("v2_", StringComparison.Ordinal))
        {
            cookieMap[LTUID_V2] = aid;
            cookieMap[LTOKEN_V2] = lToken;
            if (!string.IsNullOrEmpty(mid))
            {
                cookieMap[LTMID_V2] = mid;
            }
        }

        return new(cookieMap);
    }

    public bool IsEmpty()
    {
        return inner.Count <= 0;
    }

    public bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
    {
        return inner.TryGetValue(key, out value);
    }

    public string? GetValueOrDefault(string key)
    {
        return inner.GetValueOrDefault(key);
    }

    public override string ToString()
    {
        StringBuilder resultBuilder = new();

        IEnumerator<KeyValuePair<string, string>> enumerator = inner.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return string.Empty;
        }

        KeyValuePair<string, string> first = enumerator.Current;
        resultBuilder.Append(first.Key).Append('=').Append(first.Value);

        if (!enumerator.MoveNext())
        {
            return resultBuilder.ToString();
        }

        do
        {
            resultBuilder.Append(';');
            KeyValuePair<string, string> current = enumerator.Current;
            resultBuilder.Append(current.Key).Append('=').Append(current.Value);
        }
        while (enumerator.MoveNext());

        return resultBuilder.ToString();
    }
}