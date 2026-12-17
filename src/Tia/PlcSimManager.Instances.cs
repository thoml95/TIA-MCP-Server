using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using Siemens.Simatic.Simulation.Runtime;

namespace TiaOpennessMcp.Tia
{
    // Life cycle of S7-PLCSIM Advanced instances through the Runtime API: register, power on/off, unregister,
    // and saving/restoring the virtual memory card (ArchiveStorage/RetrieveStorage) as a snapshot for repeatable tests.
    public partial class PlcSimManager
    {
        public const uint DefaultPowerTimeoutMs = 60000;

        public PlcSimInstanceInfo CreateInstance(string name, string? cpuType, string? articleNumber, bool powerOn, uint timeoutMs,
            string? ipAddress = null, string? subnetMask = null, string? defaultGateway = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("instance_name is required.");
            name = name.Trim();
            if (FindRegistered(name) != null)
                throw new ArgumentException($"A PLCSIM Advanced instance named '{name}' is already registered.");
            SIPSuite4? ipSuite = ParseIpSuite(ipAddress, subnetMask, defaultGateway);
            if (ipSuite != null && !powerOn)
                throw new ArgumentException("ip_address needs power_on true: PLCSIM sets the IP address only on a running instance.");
            Dictionary<string, string> usedIps = IpsOfRunningInstances(name);
            if (ipSuite != null && usedIps.TryGetValue(ipAddress!.Trim(), out string? owner))
                throw new ArgumentException($"IP address {ipAddress} is already used by the running instance '{owner}'.");

            IInstance instance;
            if (!string.IsNullOrWhiteSpace(articleNumber))
            {
                instance = SimulationRuntimeManager.RegisterInstance(articleNumber!.Trim(), name);
            }
            else
            {
                ECPUType type = ParseCpuType(cpuType);
                instance = SimulationRuntimeManager.RegisterInstance(type, name);
            }

            var info = Describe(instance);
            info.Actions.Add("registered");
            if (powerOn)
            {
                PowerOn(instance, timeoutMs, info);
                ApplyIpAndCheckConflicts(instance, ipSuite, ipAddress?.Trim(), usedIps, powerOffOnConflict: true, timeoutMs, info);
                info = Describe(instance, info);
            }
            return info;
        }

        // Sets the IP suite of interface IE1 (ID 0) right after power on, when one was given, and then compares the
        // instance's addresses with the running instances. Two instances with the same address on the PLCSIM bus make
        // TIA Portal reach the wrong one, so a conflicting new instance is powered off again.
        // Returns false when the instance was powered off because of an address conflict.
        private static bool ApplyIpAndCheckConflicts(IInstance instance, SIPSuite4? ipSuite, string? ipText, Dictionary<string, string> usedIps,
            bool powerOffOnConflict, uint timeoutMs, PlcSimInstanceInfo info)
        {
            if (ipSuite != null)
            {
                SetIpWithRetry(instance, ipSuite.Value);
                info.Actions.Add($"IP set to {ipText}");
            }

            var conflicts = OwnConflicts(instance, ipSuite != null ? ipText : null, usedIps);
            if (conflicts.Count == 0)
                return true;

            if (powerOffOnConflict)
            {
                instance.PowerOff(timeoutMs);
                info.Actions.Add("powered off again (address conflict)");
                info.Warnings.Add($"The instance came up with {string.Join(", ", conflicts)}. It was powered off again so TIA Portal does not reach the wrong instance. " +
                    "Power it on with plcsim_set_power and ip_address.");
                return false;
            }
            info.Warnings.Add($"Address conflict: {string.Join(", ", conflicts)}. TIA Portal may reach the wrong instance; set another IP with plcsim_set_power ip_address or power one instance off.");
            return true;
        }

        private static SIPSuite4? ParseIpSuite(string? ipAddress, string? subnetMask, string? defaultGateway)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                return null;
            string ip = ipAddress!.Trim();
            string mask = string.IsNullOrWhiteSpace(subnetMask) ? "255.255.255.0" : subnetMask!.Trim();
            string gateway = string.IsNullOrWhiteSpace(defaultGateway) ? "0.0.0.0" : defaultGateway!.Trim();
            foreach (var (label, value) in new[] { ("ip_address", ip), ("subnet_mask", mask), ("default_gateway", gateway) })
            {
                if (!IPAddress.TryParse(value, out IPAddress? parsed) || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || value.Count(c => c == '.') != 3)
                    throw new ArgumentException($"{label} '{value}' is not an IPv4 address.");
            }
            return new SIPSuite4(ip, mask, gateway);
        }

        // Addresses of all instances that are not off, except the named one: address -> instance name.
        private static Dictionary<string, string> IpsOfRunningInstances(string exceptName)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (SInstanceInfo other in SimulationRuntimeManager.RegisteredInstanceInfo ?? new SInstanceInfo[0])
            {
                if (string.Equals(other.Name, exceptName, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    IInstance instance = SimulationRuntimeManager.CreateInterface(other.ID);
                    if (instance.OperatingState == EOperatingState.Off)
                        continue;
                    foreach (string ip in instance.ControllerIP ?? new string[0])
                    {
                        if (!string.IsNullOrEmpty(ip) && ip != "0.0.0.0" && !map.ContainsKey(ip))
                            map[ip] = other.Name;
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            }
            return map;
        }

        public PlcSimInstanceInfo SetPower(string name, bool on, uint timeoutMs,
            string? ipAddress = null, string? subnetMask = null, string? defaultGateway = null)
        {
            IInstance instance = GetRegistered(name);
            var info = new PlcSimInstanceInfo();
            SIPSuite4? ipSuite = ParseIpSuite(ipAddress, subnetMask, defaultGateway);
            if (ipSuite != null && !on)
                throw new ArgumentException("ip_address is only used with state 'on'.");
            if (on)
            {
                Dictionary<string, string> usedIps = IpsOfRunningInstances(instance.Name);
                if (ipSuite != null && usedIps.TryGetValue(ipAddress!.Trim(), out string? owner))
                    throw new ArgumentException($"IP address {ipAddress} is already used by the running instance '{owner}'.");
                bool poweredOnNow = instance.OperatingState == EOperatingState.Off;
                if (poweredOnNow)
                    PowerOn(instance, timeoutMs, info);
                else
                    info.Actions.Add($"already powered on ({instance.OperatingState})");
                // Only an instance this call switched on is switched off again on a conflict; a running one only gets a warning.
                ApplyIpAndCheckConflicts(instance, ipSuite, ipAddress?.Trim(), usedIps, powerOffOnConflict: poweredOnNow, timeoutMs, info);
            }
            else
            {
                if (instance.OperatingState == EOperatingState.Off)
                    info.Actions.Add("already powered off");
                else
                {
                    instance.PowerOff(timeoutMs);
                    info.Actions.Add("powered off");
                }
            }
            if (!on)
                ForgetConnectionTo(name);
            return Describe(instance, info);
        }

        public PlcSimInstanceInfo DeleteInstance(string name, bool powerOffFirst, bool deleteStorage, uint timeoutMs)
        {
            IInstance instance = GetRegistered(name);
            var info = Describe(instance);
            if (instance.OperatingState != EOperatingState.Off)
            {
                if (!powerOffFirst)
                    throw new InvalidOperationException($"Instance '{name}' is {instance.OperatingState}. Power it off first or pass power_off true.");
                instance.PowerOff(timeoutMs);
                info.Actions.Add("powered off");
            }
            if (deleteStorage)
            {
                instance.CleanupStoragePath();
                info.Actions.Add("storage deleted");
            }
            instance.UnregisterInstance();
            info.Actions.Add("unregistered");
            info.OperatingState = "Unregistered";
            ForgetConnectionTo(name);
            return info;
        }

        public PlcSimInstanceInfo ArchiveStorage(string name, string filePath, bool allowPowerCycle, uint timeoutMs)
        {
            string full = Path.GetFullPath(RequirePath(filePath));
            string? dir = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                throw new ArgumentException($"The folder '{dir}' does not exist.");
            if (File.Exists(full))
                throw new ArgumentException($"'{full}' already exists; choose another file name.");

            IInstance instance = GetRegistered(name);
            var info = new PlcSimInstanceInfo { StorageFile = full };
            RunStorageOperation(instance, "archive", () => instance.ArchiveStorage(full), allowPowerCycle, timeoutMs, info);
            info.Actions.Add("storage archived");
            return Describe(instance, info);
        }

        public PlcSimInstanceInfo RetrieveStorage(string name, string filePath, bool allowPowerCycle, uint timeoutMs)
        {
            string full = Path.GetFullPath(RequirePath(filePath));
            if (!File.Exists(full))
                throw new ArgumentException($"The archive '{full}' does not exist.");

            IInstance instance = GetRegistered(name);
            var info = new PlcSimInstanceInfo { StorageFile = full };
            RunStorageOperation(instance, "retrieve", () => instance.RetrieveStorage(full), allowPowerCycle, timeoutMs, info);
            info.Actions.Add("storage retrieved");
            if (string.Equals(_connectedName, name, StringComparison.OrdinalIgnoreCase))
                RefreshTagCache();
            return Describe(instance, info);
        }

        // Tries the operation as is. When the runtime refuses it because of the operating state, it powers the
        // instance off, repeats the operation, powers it on again and puts it back into RUN if it was running,
        // but only when the caller allowed a power cycle.
        private void RunStorageOperation(IInstance instance, string what, Action operation, bool allowPowerCycle, uint timeoutMs, PlcSimInstanceInfo info)
        {
            EOperatingState before = instance.OperatingState;
            try
            {
                operation();
                return;
            }
            catch (SimulationRuntimeException ex) when (before != EOperatingState.Off && IsStateError(ex.RuntimeErrorCode))
            {
                if (!allowPowerCycle)
                    throw new InvalidOperationException(
                        $"PLCSIM Advanced refused to {what} the storage while the instance is {before} ({ex.RuntimeErrorCode}). " +
                        "Power it off first (plcsim_set_power) or pass allow_power_cycle true.", ex);
            }

            // In Softbus mode PLCSIM forgets an IP set with SetIPSuite when the instance restarts, so it can come back
            // with the default address of another running instance. Remember the address and check after power on.
            SIPSuite4? suiteBefore = null;
            string? ipBefore = null;
            try
            {
                SIPSuite4[]? suites = instance.ControllerIPSuite4;
                if (suites != null && suites.Length > 0)
                {
                    suiteBefore = suites[0];
                    ipBefore = suites[0].IPAddress.IPString;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }

            instance.PowerOff(timeoutMs);
            info.Actions.Add("powered off");
            operation();
            PowerOn(instance, timeoutMs, info);

            Dictionary<string, string> usedIps = IpsOfRunningInstances(instance.Name);
            if (OwnConflicts(instance, null, usedIps).Count > 0 && suiteBefore != null && !string.IsNullOrEmpty(ipBefore) && !usedIps.ContainsKey(ipBefore!))
            {
                SetIpWithRetry(instance, suiteBefore.Value);
                info.Actions.Add($"IP {ipBefore} set again (PLCSIM had reset it after the restart)");
            }
            if (!ApplyIpAndCheckConflicts(instance, null, null, usedIps, powerOffOnConflict: true, timeoutMs, info))
                return;
            if (before == EOperatingState.Run)
            {
                instance.Run(timeoutMs);
                info.Actions.Add("set to RUN");
            }
        }

        private static void SetIpWithRetry(IInstance instance, SIPSuite4 suite)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    instance.SetIPSuite(0, suite, true);
                    return;
                }
                catch (SimulationRuntimeException ex) when (ex.RuntimeErrorCode == ERuntimeErrorCode.InvalidOperatingState && attempt < 20)
                {
                    Thread.Sleep(500); // still booting
                }
            }
        }

        private static List<string> OwnConflicts(IInstance instance, string? ipText, Dictionary<string, string> usedIps)
        {
            string[] own;
            try { own = instance.ControllerIP ?? new string[0]; }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { own = new string[0]; }
            if (!string.IsNullOrEmpty(ipText))
                own = new[] { ipText! };
            return own.Where(ip => usedIps.ContainsKey(ip)).Select(ip => $"{ip} (used by '{usedIps[ip]}')").ToList();
        }

        private static bool IsStateError(ERuntimeErrorCode code) =>
            code == ERuntimeErrorCode.InvalidOperatingState || code == ERuntimeErrorCode.NotAllowed ||
            code == ERuntimeErrorCode.WrongModuleState || code == ERuntimeErrorCode.InstanceAlreadyRunning;

        private static void PowerOn(IInstance instance, uint timeoutMs, PlcSimInstanceInfo info)
        {
            ERuntimeErrorCode code = instance.PowerOn(timeoutMs);
            if (code != ERuntimeErrorCode.OK && !code.ToString().StartsWith("Warning", StringComparison.Ordinal))
                throw new InvalidOperationException($"PowerOn of '{instance.Name}' failed: {code}.");
            info.Actions.Add(code == ERuntimeErrorCode.OK ? "powered on" : $"powered on ({code})");
        }

        private static string RequirePath(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("file_path is required.");
            if (!Path.IsPathRooted(filePath))
                throw new ArgumentException("file_path must be an absolute path.");
            return filePath!.Trim();
        }

        private static ECPUType ParseCpuType(string? cpuType)
        {
            string value = string.IsNullOrWhiteSpace(cpuType) ? nameof(ECPUType.CPU1500_Unspecified) : cpuType!.Trim();
            if (Enum.TryParse(value, ignoreCase: true, out ECPUType type) && Enum.IsDefined(typeof(ECPUType), type))
                return type;
            throw new ArgumentException($"Unknown cpu_type '{value}'. Examples: CPU1500_Unspecified, CPU1511, CPU1516F, ET200SP_Unspecified, CPU1512SP. " +
                "All values: " + string.Join(", ", Enum.GetNames(typeof(ECPUType))) + ".");
        }

        private static SInstanceInfo? FindRegistered(string name)
        {
            SInstanceInfo[]? infos = SimulationRuntimeManager.RegisteredInstanceInfo;
            if (infos == null)
                return null;
            foreach (SInstanceInfo info in infos)
            {
                if (string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase))
                    return info;
            }
            return null;
        }

        private static IInstance GetRegistered(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("instance_name is required.");
            SInstanceInfo? info = FindRegistered(name!.Trim());
            if (info == null)
            {
                var names = (SimulationRuntimeManager.RegisteredInstanceInfo ?? new SInstanceInfo[0]).Select(i => i.Name);
                throw new ArgumentException($"No PLCSIM Advanced instance named '{name}'. Registered: {string.Join(", ", names)}.");
            }
            return SimulationRuntimeManager.CreateInterface(info.Value.ID);
        }

        private void ForgetConnectionTo(string name)
        {
            if (string.Equals(_connectedName, name, StringComparison.OrdinalIgnoreCase))
                Disconnect();
        }

        private static PlcSimInstanceInfo Describe(IInstance instance, PlcSimInstanceInfo? into = null)
        {
            var info = into ?? new PlcSimInstanceInfo();
            info.Name = instance.Name;
            info.ID = instance.ID;
            try { info.OperatingState = instance.OperatingState.ToString(); } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            try { info.CPUType = instance.CPUType.ToString(); } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            try { info.CommunicationInterface = instance.CommunicationInterface.ToString(); } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            try { info.IP = instance.ControllerIP != null ? string.Join(", ", instance.ControllerIP) : ""; } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            try { info.StoragePath = instance.StoragePath; } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            try { info.NetworkMode = SimulationRuntimeManager.NetworkMode.ToString(); } catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            return info;
        }
    }

    public class PlcSimInstanceInfo
    {
        public string Name { get; set; } = "";
        public int ID { get; set; }
        public string OperatingState { get; set; } = "";
        public string CPUType { get; set; } = "";
        public string CommunicationInterface { get; set; } = "";
        public string NetworkMode { get; set; } = "";
        public string IP { get; set; } = "";
        public string? StoragePath { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? StorageFile { get; set; }
        public List<string> Actions { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
    }
}
