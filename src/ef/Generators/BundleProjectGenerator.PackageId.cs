// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Tools.Generators;

internal partial class BundleProjectGenerator
{
    // The package that contains the project's Design assembly. A Prolepsis build has its own package ID.
    public string DesignPackageId { get; set; } = OperationExecutorBase.DesignAssemblyName;
}
