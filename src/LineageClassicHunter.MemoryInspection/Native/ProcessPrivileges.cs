using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LineageClassicHunter.MemoryInspection.Native;

/// <summary>Whether this process holds and enabled <c>SeDebugPrivilege</c>.</summary>
internal enum DebugPrivilegeState
{
    /// <summary>Enabled: the process can open others its token's groups would otherwise be denied (needs elevation to hold it).</summary>
    Enabled,

    /// <summary>The token does not hold the privilege. This is the normal case for a non-elevated process; run as administrator.</summary>
    NotHeld,

    /// <summary>Enabling failed for another reason (e.g. the token could not be opened); the Win32 error is in <c>Result.Error</c>.</summary>
    Failed,
}

/// <summary>
/// Enables <c>SeDebugPrivilege</c> on the current process. This is the standard, documented privilege that debuggers and
/// tools such as Task Manager use to open processes owned by another user or running elevated. It only adjusts this
/// process's own access token through <c>AdjustTokenPrivileges</c>; it does not touch, unprotect or circumvent the target
/// process. It therefore does nothing against a protected process or anti-cheat that strips handle rights in the kernel —
/// those stay denied and are reported as such.
/// </summary>
internal static class ProcessPrivileges
{
    /// <summary>The outcome of the last <see cref="EnableDebugPrivilege"/> and, when it failed, the Win32 error.</summary>
    internal readonly record struct Result(DebugPrivilegeState State, int Error);

    public static Result EnableDebugPrivilege()
    {
        if (!NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(),
                NativeMethods.TokenAdjustPrivileges | NativeMethods.TokenQuery,
                out SafeAccessTokenHandle token))
        {
            return new Result(DebugPrivilegeState.Failed, Marshal.GetLastPInvokeError());
        }

        using (token)
        {
            if (!NativeMethods.LookupPrivilegeValue(null, NativeMethods.SeDebugName, out var luid))
            {
                return new Result(DebugPrivilegeState.Failed, Marshal.GetLastPInvokeError());
            }

            var privileges = new NativeMethods.TokenPrivileges
            {
                PrivilegeCount = 1,
                Privilege = new NativeMethods.LuidAndAttributes { Luid = luid, Attributes = NativeMethods.SePrivilegeEnabled },
            };

            // AdjustTokenPrivileges succeeds even when the token does not hold the privilege; only the last error tells us.
            if (!NativeMethods.AdjustTokenPrivileges(token, false, in privileges, 0, 0, 0))
            {
                return new Result(DebugPrivilegeState.Failed, Marshal.GetLastPInvokeError());
            }

            var error = Marshal.GetLastPInvokeError();
            return error == NativeMethods.ErrorNotAllAssigned
                ? new Result(DebugPrivilegeState.NotHeld, error)
                : new Result(DebugPrivilegeState.Enabled, 0);
        }
    }
}
