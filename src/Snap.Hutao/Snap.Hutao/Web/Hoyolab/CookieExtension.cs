// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Web.Hoyolab;

[SuppressMessage("", "SA1310")]
internal static class CookieExtension
{
    private const string DEVICEFP = "DEVICEFP";

    extension(Cookie source)
    {
        public bool TryGetLoginTicket([NotNullWhen(true)] out Cookie? cookie)
        {
            return source.TryGetValuesToCookie([Cookie.LOGIN_TICKET, Cookie.LOGIN_UID], out cookie);
        }

        public bool TryGetSToken([NotNullWhen(true)] out Cookie? cookie)
        {
            return source.TryGetValuesToCookie([Cookie.MID, Cookie.STOKEN, Cookie.STUID], out cookie);
        }

        public bool TryGetLToken([NotNullWhen(true)] out Cookie? cookie)
        {
            if (source.TryGetValuesToCookie([Cookie.LTOKEN, Cookie.LTUID], out cookie))
            {
                return true;
            }

            if (!source.TryGetValue(Cookie.LTOKEN_V2, out string? lToken))
            {
                cookie = default;
                return false;
            }

            string? aid = source.GetValueOrDefault(Cookie.LTUID_V2)
                ?? source.GetValueOrDefault(Cookie.LTUID)
                ?? source.GetValueOrDefault(Cookie.ACCOUNT_ID_V2)
                ?? source.GetValueOrDefault(Cookie.ACCOUNT_ID)
                ?? source.GetValueOrDefault(Cookie.STUID);

            if (string.IsNullOrEmpty(aid))
            {
                cookie = default;
                return false;
            }

            string? mid = source.GetValueOrDefault(Cookie.LTMID_V2)
                ?? source.GetValueOrDefault(Cookie.ACCOUNT_MID_V2)
                ?? source.GetValueOrDefault(Cookie.MID);

            cookie = Cookie.FromLToken(aid, mid, lToken);
            return true;
        }

        public bool TryGetCookieToken([NotNullWhen(true)] out Cookie? cookie)
        {
            if (source.TryGetValuesToCookie([Cookie.ACCOUNT_ID, Cookie.COOKIE_TOKEN], out cookie))
            {
                return true;
            }

            if (!source.TryGetValue(Cookie.COOKIE_TOKEN_V2, out string? cookieToken))
            {
                cookie = default;
                return false;
            }

            string? aid = source.GetValueOrDefault(Cookie.ACCOUNT_ID_V2)
                ?? source.GetValueOrDefault(Cookie.ACCOUNT_ID)
                ?? source.GetValueOrDefault(Cookie.LTUID_V2)
                ?? source.GetValueOrDefault(Cookie.LTUID)
                ?? source.GetValueOrDefault(Cookie.STUID);

            if (string.IsNullOrEmpty(aid))
            {
                cookie = default;
                return false;
            }

            string? mid = source.GetValueOrDefault(Cookie.ACCOUNT_MID_V2)
                ?? source.GetValueOrDefault(Cookie.MID);

            cookie = Cookie.FromCookieToken(aid, mid, cookieToken);
            return true;
        }

        public bool TryGetDeviceFp([NotNullWhen(true)] out string? deviceFp)
        {
            return source.TryGetValue(DEVICEFP, out deviceFp);
        }

        private bool TryGetValuesToCookie(in ReadOnlySpan<string> keys, [NotNullWhen(true)] out Cookie? cookie)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keys.Length);
            SortedDictionary<string, string> cookieMap = [];

            foreach (ref readonly string key in keys)
            {
                if (source.TryGetValue(key, out string? value))
                {
                    cookieMap.TryAdd(key, value);
                }
                else
                {
                    cookie = default;
                    return false;
                }
            }

            cookie = new(cookieMap);
            return true;
        }
    }
}