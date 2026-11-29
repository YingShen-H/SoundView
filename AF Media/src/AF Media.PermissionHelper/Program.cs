using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AFMedia.PermissionHelper;

internal static class Program
{
    private const string UserSidArgument = "--user-sid";
    private const string PerformanceLogUsersSid = "S-1-5-32-559";
    private const int ErrorSuccess = 0;
    private const int ErrorMemberInAlias = 1378;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (ResolveUserSid(args) is not { } userSid)
            {
                return 1;
            }

            var groupName = ResolveGroupName();
            if (groupName is null)
            {
                return 2;
            }

            return AddMember(groupName, userSid);
        }
        catch (Exception exception) when (
            exception is IdentityNotMappedException or
            InvalidOperationException or
            System.ComponentModel.Win32Exception)
        {
            return 1;
        }
    }

    private static SecurityIdentifier? ResolveUserSid(string[] args)
    {
        for (var index = 0; index + 1 < args.Length; index++)
        {
            if (!string.Equals(args[index], UserSidArgument, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                return new SecurityIdentifier(args[index + 1]);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        return null;
    }

    private static string? ResolveGroupName()
    {
        var groupSid = new SecurityIdentifier(PerformanceLogUsersSid);
        if (groupSid.Translate(typeof(NTAccount)) is not NTAccount account)
        {
            return null;
        }

        var separator = account.Value.IndexOf('\\');
        return separator >= 0 && separator + 1 < account.Value.Length
            ? account.Value[(separator + 1)..]
            : account.Value;
    }

    private static int AddMember(string groupName, SecurityIdentifier userSid)
    {
        var sidBuffer = Marshal.AllocHGlobal(userSid.BinaryLength);
        var memberBuffer = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            var sidBytes = new byte[userSid.BinaryLength];
            userSid.GetBinaryForm(sidBytes, 0);
            Marshal.Copy(sidBytes, 0, sidBuffer, sidBytes.Length);
            Marshal.WriteIntPtr(memberBuffer, sidBuffer);
            var result = NetLocalGroupAddMembers(
                null,
                groupName,
                level: 0,
                memberBuffer,
                totalEntries: 1);
            return result is ErrorSuccess or ErrorMemberInAlias ? ErrorSuccess : result;
        }
        finally
        {
            Marshal.FreeHGlobal(memberBuffer);
            Marshal.FreeHGlobal(sidBuffer);
        }
    }

    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupAddMembers(
        string? serverName,
        string groupName,
        int level,
        IntPtr buffer,
        int totalEntries);
}
