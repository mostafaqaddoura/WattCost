using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using WattCost.Core.Reports;

namespace WattCost.Service;

/// <summary>A person signed in to Windows. LogonTime changes with every sign-in, but not when the screen is locked or the user is switched.</summary>
internal sealed record SignedInUser(string Sid, string Name, long LogonTime);

internal interface IUserSessions
{
    /// <summary>The user at the screen. Null while the sign-in screen waits for someone.</summary>
    SignedInUser? Active();
    SignedInUser? InSession(uint session);
    /// <summary>Everyone who has a user folder on this computer.</summary>
    IReadOnlyList<UserAccount> All();
}

internal sealed partial class UserSessions : IUserSessions
{
    private const uint NoSession = 0xFFFFFFFF;
    private const int SessionInfo = 24, ActiveState = 0;
    private readonly Dictionary<uint, SignedInUser> _known = [];
    private readonly Lock _gate = new();

    public SignedInUser? Active()
    {
        var console = WTSGetActiveConsoleSessionId();
        if (console != NoSession && InSession(console) is { } user) return user;
        // Someone working over Remote Desktop.
        if (!WTSEnumerateSessionsW(0, 0, 1, out var list, out var count)) return null;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var session = Marshal.PtrToStructure<Session>(list + i * Marshal.SizeOf<Session>());
                if (session.State == ActiveState && InSession(session.Id) is { } remote) return remote;
            }
            return null;
        }
        finally { WTSFreeMemory(list); }
    }

    public SignedInUser? InSession(uint session)
    {
        if (!WTSQuerySessionInformationW(0, session, SessionInfo, out var buffer, out var size)) return null;
        Info info;
        try { info = size >= Marshal.SizeOf<Info>() ? Marshal.PtrToStructure<Info>(buffer) : default; }
        finally { WTSFreeMemory(buffer); }
        if (string.IsNullOrEmpty(info.User)) return null;
        lock (_gate)
        {
            if (_known.TryGetValue(session, out var known) && known.LogonTime == info.LogonTime && known.Name == info.User) return known;
            if (FindSid(session, info) is not { } sid) return null;
            return _known[session] = new SignedInUser(sid, info.User, info.LogonTime);
        }
    }

    private static string? FindSid(uint session, Info info)
    {
        // Works for every kind of account, but only for the service. A copy started by hand looks the name up instead.
        if (WTSQueryUserToken(session, out var token))
        {
            try { using var identity = new WindowsIdentity(token); return identity.User?.Value; }
            finally { CloseHandle(token); }
        }
        try { return new NTAccount(info.Domain, info.User).Translate(typeof(SecurityIdentifier)).Value; }
        catch (Exception e) when (e is IdentityNotMappedException or SystemException) { return null; }
    }

    public IReadOnlyList<UserAccount> All()
    {
        using var profiles = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        var list = new List<UserAccount>();
        // People have these identifiers, on the computer, in a domain or in Microsoft Entra. Services have shorter ones.
        foreach (var sid in (profiles?.GetSubKeyNames() ?? []).Where(s => s.StartsWith("S-1-5-21-", StringComparison.Ordinal) || s.StartsWith("S-1-12-1-", StringComparison.Ordinal)))
            try { list.Add(new UserAccount(sid, new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value.Split('\\')[^1])); }
            catch (Exception e) when (e is IdentityNotMappedException or ArgumentException or SystemException) { /* A deleted account, or a leftover key. */ }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Session
    {
        public uint Id;
        public nint Name;
        public int State;
    }

    // WTSINFOW
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Info
    {
        public int State;
        public uint Id;
        public int InBytes, OutBytes, InFrames, OutFrames, InCompressed, OutCompressed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Station;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string User;
        public long ConnectTime, DisconnectTime, LastInputTime, LogonTime, CurrentTime;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint WTSGetActiveConsoleSessionId();

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSEnumerateSessionsW(nint server, int reserved, int version, out nint sessions, out int count);

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformationW(nint server, uint session, int kind, out nint buffer, out int size);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint memory);

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQueryUserToken(uint session, out nint token);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
