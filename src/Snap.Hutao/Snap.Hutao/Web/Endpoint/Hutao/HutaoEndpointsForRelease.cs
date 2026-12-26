// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Core.IO.Http;

namespace Snap.Hutao.Web.Endpoint.Hutao;

[Service(ServiceLifetime.Singleton, typeof(IHutaoEndpoints), Key = HutaoEndpointsKind.Release)]
internal sealed class HutaoEndpointsForRelease : IHutaoEndpoints
{
    string IHomaRootAccess.Root { get => HutaoHosts.ApiRoot; }

    string IInfrastructureRootAccess.Root { get => HutaoHosts.ApiRoot; }

    string IInfrastructureRawRootAccess.RawRoot { get => HutaoHosts.ApiRoot; }
}