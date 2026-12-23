using System.Runtime.InteropServices;
using System.Text;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Profiles;

namespace TRex.GamePilot.Infrastructure.Profiles;

/// <summary>
/// Documented Windows power scheme provider using powrprof.dll APIs.
/// Enumerates and switches existing Windows power schemes only; never writes registry tweaks
/// or manufactures hidden power plans.
/// </summary>
public sealed class WindowsPowerPlanProvider : IPowerPlanProvider
{
    private const uint AccessScheme = 16;
    private const uint ErrorSuccess = 0;
    private const uint ErrorMoreData = 234;
    private const uint ErrorNoMoreItems = 259;

    public PowerPlanCapabilityStatus InspectCapability()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new PowerPlanCapabilityStatus(
                IsSupported: false,
                CanSwitchPlans: false,
                ActivePlan: null,
                AvailablePlans: [],
                StatusMessage: "Windows power scheme APIs are only available on Windows.");
        }

        var activeResult = GetActivePlanGuid();
        var activeGuid = activeResult.IsSuccess ? activeResult.Value : Guid.Empty;
        var plans = EnumerateSchemes(activeGuid);
        var activeInfo = plans.FirstOrDefault(p => p.IsActive);

        if (plans.Count == 0)
        {
            return new PowerPlanCapabilityStatus(
                IsSupported: false,
                CanSwitchPlans: false,
                ActivePlan: null,
                AvailablePlans: [],
                StatusMessage: "No Windows power schemes were returned by PowerEnumerate (may be restricted by system policy).");
        }

        if (plans.Count == 1)
        {
            return new PowerPlanCapabilityStatus(
                IsSupported: true,
                CanSwitchPlans: false,
                ActivePlan: activeInfo ?? plans[0],
                AvailablePlans: plans,
                StatusMessage: $"Only 1 Windows power plan ('{plans[0].FriendlyName}') exists on this PC (common on Windows 11 Modern Standby laptops). Switching requires at least 2 existing Windows power plans.");
        }

        return new PowerPlanCapabilityStatus(
            IsSupported: true,
            CanSwitchPlans: true,
            ActivePlan: activeInfo ?? plans[0],
            AvailablePlans: plans,
            StatusMessage: $"Verified powrprof.dll support: {plans.Count} existing Windows power plan(s) available. Active plan: '{(activeInfo ?? plans[0]).FriendlyName}'.");
    }

    public OperationResult<Guid> GetActivePlanGuid()
    {
        if (!OperatingSystem.IsWindows())
        {
            return OperationResult.Failure<Guid>("POWER_UNSUPPORTED_OS", "Power plan API requires Windows.");
        }

        var status = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out var ptr);
        if (status != ErrorSuccess || ptr == IntPtr.Zero)
        {
            return OperationResult.Failure<Guid>("POWER_READ_FAILED", $"PowerGetActiveScheme failed with Win32 status {status}.");
        }

        try
        {
            var guid = Marshal.PtrToStructure<Guid>(ptr);
            return OperationResult.Success(guid);
        }
        finally
        {
            _ = NativeMethods.LocalFree(ptr);
        }
    }

    public OperationResult<bool> SetActivePlan(Guid schemeGuid)
    {
        if (!OperatingSystem.IsWindows())
        {
            return OperationResult.Failure<bool>("POWER_UNSUPPORTED_OS", "Power plan API requires Windows.");
        }

        if (schemeGuid == Guid.Empty)
        {
            return OperationResult.Failure<bool>("POWER_INVALID_GUID", "Target Windows power plan GUID cannot be empty.");
        }

        // Verify the requested scheme actually exists on this Windows PC before attempting to switch.
        var active = GetActivePlanGuid();
        var available = EnumerateSchemes(active.IsSuccess ? active.Value : Guid.Empty);
        if (!available.Any(p => p.SchemeGuid == schemeGuid))
        {
            return OperationResult.Failure<bool>(
                "POWER_PLAN_NOT_FOUND",
                $"Power plan GUID '{schemeGuid:D}' does not exist among this PC's available Windows power schemes.");
        }

        var status = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
        if (status != ErrorSuccess)
        {
            return OperationResult.Failure<bool>(
                "POWER_SET_FAILED",
                $"PowerSetActiveScheme failed with Win32 status {status} (may require policy permission on managed devices).");
        }

        return OperationResult.Success(true);
    }

    private static List<WindowsPowerPlanInfo> EnumerateSchemes(Guid activeGuid)
    {
        var results = new List<WindowsPowerPlanInfo>();
        var buffer = new byte[16];

        for (uint index = 0; index < 64; index++)
        {
            var size = (uint)buffer.Length;
            var status = NativeMethods.PowerEnumerate(
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                AccessScheme,
                index,
                buffer,
                ref size);

            if (status == ErrorNoMoreItems)
            {
                break;
            }

            if (status != ErrorSuccess || size < 16)
            {
                continue;
            }

            var guid = new Guid(buffer);
            var friendlyName = ReadFriendlyName(guid) ?? guid.ToString("D");
            results.Add(new WindowsPowerPlanInfo(guid, friendlyName, guid == activeGuid));
        }

        return results;
    }

    private static string? ReadFriendlyName(Guid schemeGuid)
    {
        uint size = 0;
        var probe = NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if ((probe != ErrorSuccess && probe != ErrorMoreData) || size == 0 || size > 4096)
        {
            return null;
        }

        var buffer = new byte[size];
        var status = NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref size);
        if (status != ErrorSuccess || size == 0)
        {
            return null;
        }

        var name = Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0').Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static class NativeMethods
    {
        [DllImport("powrprof.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PowerEnumerate(
            IntPtr rootPowerKey,
            IntPtr schemeGuid,
            IntPtr subGroupOfPowerSettingsGuid,
            uint accessFlags,
            uint index,
            [Out] byte[]? buffer,
            ref uint bufferSize);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PowerReadFriendlyName(
            IntPtr rootPowerKey,
            ref Guid schemeGuid,
            IntPtr subGroupOfPowerSettingsGuid,
            IntPtr powerSettingGuid,
            [Out] byte[]? buffer,
            ref uint bufferSize);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PowerGetActiveScheme(
            IntPtr userRootPowerKey,
            out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PowerSetActiveScheme(
            IntPtr userRootPowerKey,
            ref Guid schemeGuid);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr LocalFree(IntPtr hMem);
    }
}
