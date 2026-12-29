// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.SaveCheck;

/// <summary>
///     .NET calls this before the Main method of every process that has this assembly in DOTNET_STARTUP_HOOKS, also of those that don't use
///     EF Core, such as the build. So nothing here touches a type of EF Core before EF Core itself has created its diagnostic listener.
/// </summary>
// ReSharper disable once CheckNamespace
internal static class StartupHook
{
    public static void Initialize()
    {
        var directory = Environment.GetEnvironmentVariable("EF_SAVE_CHECK");
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            DiagnosticListener.AllListeners.Subscribe(new Listeners());
        }
    }

    private const string SaveChangesStarting = "Microsoft.EntityFrameworkCore.Update.SaveChangesStarting";

    private sealed class Listeners : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
            {
                listener.Subscribe(new Saves(), name => name == SaveChangesStarting);
            }
        }

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }
    }

    private sealed class Saves : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> value)
        {
            // The filter above only says which events are wanted. An event that anyone wants comes to every subscriber.
            if (value.Key != SaveChangesStarting)
            {
                return;
            }

            try
            {
                Begin(value.Value);
            }
            catch (Exception exception)
            {
                // Such as a type or member that this version of EF Core doesn't have. The save goes on, and the report says that it wasn't checked.
                File.WriteAllText(
                    Path.Combine(Environment.GetEnvironmentVariable("EF_SAVE_CHECK")!, $"broken-{Environment.ProcessId}.txt"), exception.ToString());
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Begin(object? data)
        {
            if (data is DbContextEventData { Context: { } context })
            {
                SaveCheck.Begin(context);
            }
        }

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }
    }
}
