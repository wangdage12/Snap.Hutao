// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using CommunityToolkit.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using Snap.Hutao.Core;
using Snap.Hutao.Core.Setting;
using Snap.Hutao.Service.Notification;
using Snap.Hutao.Web.Hutao;
using Snap.Hutao.Web.Hutao.Redeem;
using Snap.Hutao.Web.Hutao.Response;
using Snap.Hutao.Web.Response;

namespace Snap.Hutao.Service.Hutao;

[Service(ServiceLifetime.Singleton)]
internal sealed partial class HutaoUserOptions : ObservableObject
{
    private readonly IServiceProvider serviceProvider;
    private readonly ITaskContext taskContext;
    private readonly IMessenger messenger;

    private readonly AsyncKeyedLock<string> operationLock = new();
    private readonly AsyncManualResetEvent loginEvent = new();
    private readonly AsyncManualResetEvent infoEvent = new();

    private AuthTokenExpiration authTokenExpiration;
    // Session state and its revision are written on the UI thread.
    private long sessionRevision;
    private bool userChangedSession;

    [GeneratedConstructor]
    public partial HutaoUserOptions(IServiceProvider serviceProvider);

    [ObservableProperty]
    public partial bool IsLoggedIn { get; set; }

    [SuppressMessage("", "SA1500")]
    [SuppressMessage("", "SA1503")]
    [SuppressMessage("", "SA1513")]
    public string? UserName
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                SentrySdk.ConfigureScope(
                    static (scope, userName) =>
                    {
                        scope.User.Email = string.IsNullOrEmpty(userName) || !userName.IsEmail() ? default : userName;
                    },
                    value);
            }
        }
    } = SH.ViewServiceHutaoUserLoginOrRegisterHint;

    [ObservableProperty]
    public partial bool IsHutaoCloudAllowed { get; set; }

    [ObservableProperty]
    public partial string? CloudExpireAt { get; set; }

    [ObservableProperty]
    public partial bool IsHutaoCdnAllowed { get; set; }

    [ObservableProperty]
    public partial string? CdnExpireAt { get; set; }

    [ObservableProperty]
    public partial bool IsDeveloper { get; set; }

    [ObservableProperty]
    public partial bool IsMaintainer { get; set; }

    public async ValueTask<string?> GetActualUserNameAsync()
    {
        using (await operationLock.LockAsync(nameof(GetActualUserNameAsync)).ConfigureAwait(false))
        {
            await infoEvent.WaitAsync().ConfigureAwait(false);
            return IsLoggedIn ? UserName : default;
        }
    }

    // ThisCall:RefreshUserInfoAsync
    public async ValueTask<ValueResult<bool, string?>> GetIsHutaoCloudAllowedAsync(CancellationToken token = default)
    {
        await RefreshUserInfoAsync(token).ConfigureAwait(false);
        return new(IsHutaoCloudAllowed, authTokenExpiration.AccessToken);
    }

    // ThisCall:InitializeAsync
    public async ValueTask<string?> GetAccessTokenAsync(CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(GetAccessTokenAsync)).ConfigureAwait(false))
        {
            await loginEvent.WaitAsync().ConfigureAwait(false);
            await taskContext.SwitchToMainThreadAsync();

            if (!IsLoggedIn)
            {
                return default;
            }

            if (authTokenExpiration.ExpireAt < DateTimeOffset.UtcNow)
            {
                // Re-initialize to refresh the token
                await InitializeAsync(token).ConfigureAwait(false);
                await taskContext.SwitchToMainThreadAsync();
            }

            if (!IsLoggedIn || authTokenExpiration.ExpireAt < DateTimeOffset.UtcNow)
            {
                return default;
            }

            return authTokenExpiration.AccessToken;
        }
    }

    // ThisCall:RefreshTokenAsync
    public async ValueTask InitializeAsync(CancellationToken token = default)
    {
        await InitializeCoreAsync(false, token).ConfigureAwait(false);
    }

    public async ValueTask<bool> RestoreSessionOnStartupAsync(CancellationToken token)
    {
        try
        {
            return await InitializeCoreAsync(true, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await taskContext.SwitchToMainThreadAsync();
            if (userChangedSession)
            {
                return true;
            }

            throw;
        }
    }

    private async ValueTask<bool> InitializeCoreAsync(bool startup, CancellationToken token)
    {
        using (await operationLock.LockAsync(nameof(InitializeAsync)).ConfigureAwait(false))
        {
            await taskContext.SwitchToMainThreadAsync();
            if (startup && userChangedSession)
            {
                return true;
            }

            string username = LocalSetting.Get(SettingKeys.PassportUserName, string.Empty);
            string refreshToken = LocalSetting.Get(SettingKeys.PassportRefreshToken, string.Empty);
            long revision = sessionRevision;

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(refreshToken))
            {
                loginEvent.Set();
                infoEvent.Set();
                return true;
            }

            loginEvent.Reset();
            infoEvent.Reset();
            try
            {
                return await RefreshTokenAsync(username, refreshToken, revision, startup, token).ConfigureAwait(false);
            }
            finally
            {
                loginEvent.Set();
                infoEvent.Set();
            }
        }
    }

    [SuppressMessage("", "SH003")]
    public Task WaitUserInfoInitializationAsync()
    {
        return infoEvent.WaitAsync();
    }

    // Remote:LoginAsync -> ThisCall:AcceptAuthTokenAsync
    public async ValueTask LoginAsync(string username, string password, bool resuming = false, CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(LoginAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                HutaoPassportClient hutaoPassportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                HutaoResponse<TokenSet> response = await hutaoPassportClient.LoginAsync(username, password, token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(response, scope.ServiceProvider, out TokenSet? tokenSet))
                {
                    await taskContext.SwitchToMainThreadAsync();
                    if (!IsLoggedIn)
                    {
                        UserName = SH.ViewServiceHutaoUserLoginFailHint;
                    }
                    loginEvent.Set();
                    infoEvent.Set();
                    return;
                }

                if (!resuming)
                {
                    messenger.Send(InfoBarMessage.Information(response.GetLocalizationMessageOrMessage()));
                }

                await AcceptAuthTokenAsync(username, tokenSet, token).ConfigureAwait(false);
            }
        }
    }

    // Remote:RegisterAsync -> ThisCall:AcceptAuthTokenAsync
    public async ValueTask RegisterAsync(string username, string password, string verifyCode, CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(RegisterAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                HutaoPassportClient hutaoPassportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                HutaoResponse<TokenSet> response = await hutaoPassportClient.RegisterAsync(username, password, verifyCode, token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(response, scope.ServiceProvider, out TokenSet? tokenSet))
                {
                    await taskContext.SwitchToMainThreadAsync();
                    if (!IsLoggedIn)
                    {
                        UserName = SH.ViewServiceHutaoUserLoginFailHint;
                    }
                    loginEvent.Set();
                    infoEvent.Set();
                    return;
                }

                messenger.Send(InfoBarMessage.Information(response.GetLocalizationMessageOrMessage()));
                await AcceptAuthTokenAsync(username, tokenSet, token).ConfigureAwait(false);
            }
        }
    }

    // Remote:ResetUserNameAsync -> ThisCall:AcceptAuthTokenAsync
    public async ValueTask ResetUserNameAsync(string username, string newUserName, string verifyCode, string newVerifyCode, CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(ResetUserNameAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                HutaoPassportClient hutaoPassportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                HutaoResponse<TokenSet> response = await hutaoPassportClient.ResetUserNameAsync(username, newUserName, verifyCode, newVerifyCode, token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(response, scope.ServiceProvider, out TokenSet? tokenSet))
                {
                    return;
                }

                messenger.Send(InfoBarMessage.Information(response.GetLocalizationMessageOrMessage()));
                await AcceptAuthTokenAsync(newUserName, tokenSet, token).ConfigureAwait(false);
            }
        }
    }

    // Remote:ResetPasswordAsync -> ThisCall:AcceptAuthTokenAsync
    public async ValueTask ResetPasswordAsync(string username, string password, string verifyCode, CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(ResetPasswordAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                HutaoPassportClient hutaoPassportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                HutaoResponse<TokenSet> response = await hutaoPassportClient.ResetPasswordAsync(username, password, verifyCode, token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(response, scope.ServiceProvider, out TokenSet? tokenSet))
                {
                    return;
                }

                messenger.Send(InfoBarMessage.Information(response.GetLocalizationMessageOrMessage()));
                await AcceptAuthTokenAsync(username, tokenSet, token).ConfigureAwait(false);
            }
        }
    }

    // Remote:RefreshTokenAsync -> ThisCall:AcceptAuthTokenAsync
    private async ValueTask<bool> RefreshTokenAsync(string username, string refreshToken, long revision, bool startup, CancellationToken token)
    {
        using (await operationLock.LockAsync(nameof(RefreshTokenAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                HutaoPassportClient hutaoPassportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                HutaoResponse<TokenSet> response = await hutaoPassportClient.RefreshTokenAsync(refreshToken, token, !startup).ConfigureAwait(false);
                await taskContext.SwitchToMainThreadAsync();
                token.ThrowIfCancellationRequested();
                if (revision != sessionRevision)
                {
                    return true;
                }

                if (response.ReturnCode is Response.InternalFailure || response is { ReturnCode: 0, Data: null })
                {
                    return false;
                }

                TokenSet? tokenSet;
                bool valid = startup
                    ? ResponseValidator.TryValidateWithoutUINotification(response, out tokenSet)
                    : ResponseValidator.TryValidate(response, scope.ServiceProvider, out tokenSet);
                if (!valid || tokenSet is null)
                {
                    LocalSetting.Set(SettingKeys.PassportRefreshToken, string.Empty);
                    sessionRevision++;
                    UserName = SH.ViewServiceHutaoUserLoginFailHint;
                    authTokenExpiration = default;
                    IsLoggedIn = false;
                    ClearUserInfo();
                    loginEvent.Set();
                    infoEvent.Set();
                    return true;
                }

                return await AcceptAuthTokenAsync(username, tokenSet, token, startup, revision).ConfigureAwait(false);
            }
        }
    }

    // ThisCall:GetAccessTokenAsync -> ThisCall:PrivateRefreshUserInfoAsync
    public async ValueTask RefreshUserInfoAsync(CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(RefreshUserInfoAsync)).ConfigureAwait(false))
        {
            // Wait previous Info Event
            await infoEvent.WaitAsync().ConfigureAwait(false);

            if (!IsLoggedIn)
            {
                return;
            }

            infoEvent.Reset();

            try
            {
                if (await GetAccessTokenAsync(token).ConfigureAwait(false) is { } accessToken)
                {
                    await PrivateRefreshUserInfoAsync(accessToken, token).ConfigureAwait(false);
                }
            }
            finally
            {
                infoEvent.Set();
            }
        }
    }

    // ThisCall:GetAccessTokenAsync -> Remote:RevokeAllTokensAsync -> Remote:UnregisterAsync -> ThisCall:LogoutOrUnregisterAsync
    public async ValueTask UnregisterAsync(string username, string password, string verifyCode, CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(UnregisterAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                string? accessToken = await GetAccessTokenAsync(token).ConfigureAwait(false);
                HutaoPassportClient hutaoPassportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                HutaoResponse revokeResponse = await hutaoPassportClient.RevokeAllTokensAsync(accessToken, token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(revokeResponse, scope.ServiceProvider))
                {
                    return;
                }

                HutaoResponse unregisterResponse = await hutaoPassportClient.UnregisterAsync(accessToken, username, password, verifyCode, token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(unregisterResponse, scope.ServiceProvider))
                {
                    return;
                }

                await LogoutOrUnregisterAsync().ConfigureAwait(false);
                messenger.Send(InfoBarMessage.Information(unregisterResponse.GetLocalizationMessageOrMessage()));
            }
        }
    }

    // ThisCall:GetAccessTokenAsync -> Remote:RevokeTokenAsync -> ThisCall:LogoutOrUnregisterAsync
    public async ValueTask LogoutAsync(CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(LogoutAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                string? accessToken = await GetAccessTokenAsync(token).ConfigureAwait(false);
                HutaoPassportClient hutaoPassportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                HutaoResponse response = await hutaoPassportClient.RevokeTokenAsync(accessToken, HutaoRuntime.DeviceId, token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(response, scope.ServiceProvider))
                {
                    return;
                }

                await LogoutOrUnregisterAsync().ConfigureAwait(false);
            }
        }
    }

    // ThisCall:GetAccessTokenAsync -> Remote:UseRedeemCodeAsync -> ThisCall:PrivateRefreshUserInfoAsync
    public async ValueTask UseRedeemCodeAsync(string code, CancellationToken token = default)
    {
        using (await operationLock.LockAsync(nameof(UseRedeemCodeAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                // Allow unlogged-in users to redeem codes, which will prompt for login if necessary
                string? accessToken = await GetAccessTokenAsync(token).ConfigureAwait(false);
                HutaoRedeemCodeClient hutaoRedeemCodeClient = scope.ServiceProvider.GetRequiredService<HutaoRedeemCodeClient>();
                HutaoResponse<RedeemUseResult> response = await hutaoRedeemCodeClient.UseRedeemCodeAsync(accessToken, new(code), token).ConfigureAwait(false);

                if (!ResponseValidator.TryValidate(response, scope.ServiceProvider))
                {
                    return;
                }

                messenger.Send(InfoBarMessage.Information(response.GetLocalizationMessageOrMessage()));
                if (!string.IsNullOrEmpty(accessToken))
                {
                    await PrivateRefreshUserInfoAsync(accessToken, token).ConfigureAwait(false);
                }
            }
        }
    }

    // ThisCall:PrivateRefreshUserInfoAsync
    private async ValueTask<bool> AcceptAuthTokenAsync(string username, TokenSet tokenSet, CancellationToken token = default, bool startup = false, long? expectedRevision = null)
    {
        await taskContext.SwitchToMainThreadAsync();
        token.ThrowIfCancellationRequested();
        if (expectedRevision.HasValue && expectedRevision.Value != sessionRevision)
        {
            return true;
        }

        userChangedSession |= !expectedRevision.HasValue;
        sessionRevision++;
        LocalSetting.Update(SettingKeys.PassportUserName, string.Empty, username);
        LocalSetting.Update(SettingKeys.PassportRefreshToken, string.Empty, tokenSet.RefreshToken);

        if (!IsLoggedIn || !string.Equals(UserName, username, StringComparison.Ordinal))
        {
            ClearUserInfo();
        }

        UserName = username;
        authTokenExpiration = new(tokenSet);
        IsLoggedIn = true;
        loginEvent.Set();
        try
        {
            return await PrivateRefreshUserInfoAsync(tokenSet.AccessToken, token, startup).ConfigureAwait(false);
        }
        finally
        {
            infoEvent.Set();
        }
    }

    // Remote:GetUserInfoAsync
    private async ValueTask<bool> PrivateRefreshUserInfoAsync(string accessToken, CancellationToken token = default, bool startup = false)
    {
        await taskContext.SwitchToMainThreadAsync();
        long revision = sessionRevision;
        if (!IsLoggedIn || accessToken != authTokenExpiration.AccessToken)
        {
            return true;
        }

        using (await operationLock.LockAsync(nameof(PrivateRefreshUserInfoAsync)).ConfigureAwait(false))
        {
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                await taskContext.SwitchToBackgroundAsync();
                HutaoPassportClient passportClient = scope.ServiceProvider.GetRequiredService<HutaoPassportClient>();
                Response<UserInfo> userInfoResponse = await passportClient.GetUserInfoAsync(accessToken, token, !startup).ConfigureAwait(false);
                await taskContext.SwitchToMainThreadAsync();
                token.ThrowIfCancellationRequested();
                if (revision != sessionRevision)
                {
                    return true;
                }

                UserInfo? userInfo;
                try
                {
                    if (startup)
                    {
                        userInfo = userInfoResponse.ReturnCode is 0 ? userInfoResponse.Data : null;
                    }
                    else
                    {
                        ResponseValidator.TryValidate(userInfoResponse, scope.ServiceProvider, out userInfo);
                    }

                    if (userInfo is null)
                    {
                        infoEvent.Set();
                        return false;
                    }
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }

                IsDeveloper = userInfo.IsLicensedDeveloper;
                IsMaintainer = userInfo.IsMaintainer;

                IsHutaoCloudAllowed = IsDeveloper || userInfo.GachaLogExpireAt > DateTimeOffset.Now;
                CloudExpireAt = userInfo.GachaLogExpireAt > DateTimeOffset.Now
                    ? $"{userInfo.GachaLogExpireAt:yyyy.MM.dd HH:mm:ss}"
                    : SH.ViewServiceHutaoUserCloudNotAllowedDescription;

                IsHutaoCdnAllowed = IsDeveloper || userInfo.CdnExpireAt > DateTimeOffset.Now;
                CdnExpireAt = userInfo.CdnExpireAt > DateTimeOffset.Now
                    ? $"{userInfo.CdnExpireAt:yyyy.MM.dd HH:mm:ss}"
                    : SH.ViewServiceHutaoUserCdnNotAllowedDescription;

                infoEvent.Set();
                return true;
            }
        }
    }

    // Clears the user data
    private async ValueTask LogoutOrUnregisterAsync()
    {
        using (await operationLock.LockAsync(nameof(LogoutOrUnregisterAsync)).ConfigureAwait(false))
        {
            await taskContext.SwitchToMainThreadAsync();
            userChangedSession = true;
            sessionRevision++;
            LocalSetting.Set(SettingKeys.PassportUserName, string.Empty);
            LocalSetting.Set(SettingKeys.PassportRefreshToken, string.Empty);

            authTokenExpiration = default;
            UserName = default;
            IsLoggedIn = false;
            ClearUserInfo();
        }
    }

    private void ClearUserInfo()
    {
        IsDeveloper = false;
        IsMaintainer = false;
        IsHutaoCloudAllowed = false;
        CloudExpireAt = default;
        IsHutaoCdnAllowed = false;
        CdnExpireAt = default;
    }

    private readonly struct AuthTokenExpiration
    {
        public readonly string AccessToken;
        public readonly DateTimeOffset ExpireAt;

        public AuthTokenExpiration(TokenSet tokenSet)
        {
            AccessToken = tokenSet.AccessToken;
            ExpireAt = DateTimeOffset.Now + TimeSpan.FromSeconds(tokenSet.ExpiresIn);
        }
    }
}
