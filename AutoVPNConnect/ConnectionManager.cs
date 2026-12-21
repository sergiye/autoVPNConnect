using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AutoVPNConnect {

  class ConnectionManager {

    private const int RAS_MaxEntryName = 256;
    private const int UNLEN = 256;
    private const int PWLEN = 256;
    private const int DNLEN = 15;
    private const int RAS_MaxPhoneNumber = 128;
    private const int RAS_MaxCallbackNumber = RAS_MaxPhoneNumber;
    private const int RAS_MaxDeviceType = 16;
    private const int RAS_MaxDeviceName = 128;
    private const int MAX_PATH = 260;

    private const uint ERROR_BUFFER_TOO_SMALL = 603;
    private const uint ERROR_PORT_NOT_AVAILABLE = 633;

    private static readonly TimeSpan RasManRestartInterval = TimeSpan.FromMinutes(10);
    private static DateTime lastRasManRestart = DateTime.MinValue;

    private IntPtr hRasConn = IntPtr.Zero;
    private int busyFlag;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto, Pack = 4)]
    struct RASCONN {
      public int dwSize;
      public IntPtr hrasconn;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxEntryName + 1)]
      public string szEntryName;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxDeviceType + 1)]
      public string szDeviceType;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxDeviceName + 1)]
      public string szDeviceName;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MAX_PATH)]
      public string szPhonebook;
      public int dwSubEntry;
      public Guid guidEntry;
      public int dwFlags;
      public long luid;
      public Guid guidCorrelationId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct RASCONNSTATUS {
      public int dwSize;
      public int rasconnstate;
      public int dwError;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxDeviceType + 1)]
      public string szDeviceType;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxDeviceName + 1)]
      public string szDeviceName;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxPhoneNumber + 1)]
      public string szPhoneNumber;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct RASDIALPARAMS {
      public int dwSize;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxEntryName + 1)]
      public string szEntryName;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxPhoneNumber + 1)]
      public string szPhoneNumber;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RAS_MaxCallbackNumber + 1)]
      public string szCallbackNumber;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = UNLEN + 1)]
      public string szUserName;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = PWLEN + 1)]
      public string szPassword;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = DNLEN + 1)]
      public string szDomain;
    }

    [DllImport("rasapi32.dll", CharSet = CharSet.Auto)]
    private static extern uint RasDial(IntPtr lpRasDialExtensions, string lpszPhonebook, ref RASDIALPARAMS lpRasDialParams, int dwNotifierType, IntPtr lpvNotifier, out IntPtr lphRasConn);

    [DllImport("rasapi32.dll", SetLastError = true)]
    private static extern uint RasHangUp(IntPtr hRasConn);

    [DllImport("rasapi32.dll", CharSet = CharSet.Auto)]
    private static extern uint RasGetErrorString(uint errorCode, StringBuilder lpszErrorString, int cBufSize);

    [DllImport("rasapi32.dll", CharSet = CharSet.Auto)]
    private static extern uint RasEnumConnections([In, Out] RASCONN[] lprasconn, ref int lpcb, ref int lpcConnections);

    [DllImport("rasapi32.dll", CharSet = CharSet.Auto)]
    private static extern uint RasGetConnectStatus(IntPtr hRasConn, ref RASCONNSTATUS lpRasConnStatus);

    [DllImport("rasapi32.dll", CharSet = CharSet.Auto)]
    private static extern uint RasGetEntryDialParams(string lpszPhonebook, ref RASDIALPARAMS lpRasDialParams, ref bool lpfPassword);

    readonly SettingsManager mSettingsManager;

    public ConnectionManager(ref SettingsManager rSettingsManager) {
      mSettingsManager = rSettingsManager;
      TrackState();
      NetworkChange.NetworkAddressChanged += NetworkAddressChanged;
      watchdog = new Timer(_ => WatchdogTick(), null, WatchdogInterval, WatchdogInterval);
    }

    public event Action OnStatusChanged;

    //text and whether it is a warning
    public event Action<string, bool> OnNotify;

    //set by a manual disconnect: hanging up changes the network addresses, which must not dial straight back
    private volatile bool manuallyDisconnected;
    //a connection made outside the application ends the manual disconnect, but only once the tunnel was seen down after it
    private volatile bool downSinceManualDisconnect;

    private void NetworkAddressChanged(object sender, EventArgs e) {
      if (manuallyDisconnected) {
        if (!VpnIsConnected())
          downSinceManualDisconnect = true;
        else if (downSinceManualDisconnect)
          manuallyDisconnected = false;
      }
      TrackState();
      if (mSettingsManager.Reconnect) {
        RestoreConnection();
      }
      OnStatusChanged?.Invoke();
    }

    public bool IsBusy => Volatile.Read(ref busyFlag) != 0;

    //claims the single dial slot: network events, the watchdog and the buttons run on different threads, and two concurrent
    //dials collide on the same port, which gives a self-inflicted 633 and a machine-wide RasMan restart to "fix" it
    private bool TryBeginBusy() {
      if (Interlocked.CompareExchange(ref busyFlag, 1, 0) != 0)
        return false;
      OnStatusChanged?.Invoke();
      return true;
    }

    private void EndBusy() {
      Volatile.Write(ref busyFlag, 0);
      OnStatusChanged?.Invoke();
    }

    public static IEnumerable<NetworkInterface> GetActiveVpnConnections(string connectionName = null) {
      if (!NetworkInterface.GetIsNetworkAvailable())
        yield break;

      var interfaces = NetworkInterface.GetAllNetworkInterfaces();
      foreach (var ni in interfaces) {
        if (ni.NetworkInterfaceType == NetworkInterfaceType.Ppp &&
            ni.NetworkInterfaceType != NetworkInterfaceType.Loopback && 
            ni.OperationalStatus == OperationalStatus.Up) {
          yield return ni;
          if (!string.IsNullOrEmpty(connectionName) && ni.Name == connectionName)
            yield break;
        }
      }
    }

    public bool VpnIsConnected() {
      var vpnConnectionName = mSettingsManager.VpnConnectionName;
      return GetActiveVpnConnections(vpnConnectionName).Any();
      //todo: hRasConn = IntPtr.Zero;
    }

    public void ToggleConnection() {
      Task.Run(() => {
        if (VpnIsConnected()) {
          downSinceManualDisconnect = false;
          manuallyDisconnected = true;
          var connected = DisconnectFromVpn() != null && VpnIsConnected();
          if (connected)
            manuallyDisconnected = false; //still connected, keep restoring after drops
          else
            downSinceManualDisconnect = !VpnIsConnected();
        }
        else {
          manuallyDisconnected = false;
          var error = ConnectToVpn();
          RecordAttempt(error);
          if (error != BusyResult)
            SetLastError(error);
        }
      });
    }

    private string GetRasError(uint errorCode) {
      var sb = new StringBuilder(512);
      RasGetErrorString(errorCode, sb, sb.Capacity);
      return $"Error {errorCode}: {sb}";
    }

    //RasHangUp is asynchronous: the port is released only after the connection state machine terminates
    private static uint HangUp(IntPtr conn) {
      var ret = RasHangUp(conn);
      var status = new RASCONNSTATUS { dwSize = Marshal.SizeOf(typeof(RASCONNSTATUS)) };
      var deadline = DateTime.UtcNow.AddSeconds(5);
      while (DateTime.UtcNow < deadline && RasGetConnectStatus(conn, ref status) == 0) {
        Thread.Sleep(100);
      }
      return ret;
    }

    private static List<RASCONN> EnumConnections() {
      var size = Marshal.SizeOf(typeof(RASCONN));
      var conns = new RASCONN[1];
      conns[0].dwSize = size;
      var cb = size;
      var count = 0;
      var ret = RasEnumConnections(conns, ref cb, ref count);
      if (ret == ERROR_BUFFER_TOO_SMALL) {
        conns = new RASCONN[cb / size + 1];
        for (var i = 0; i < conns.Length; i++)
          conns[i].dwSize = size;
        cb = conns.Length * size;
        ret = RasEnumConnections(conns, ref cb, ref count);
      }
      return ret == 0 ? conns.Take(count).ToList() : new List<RASCONN>();
    }

    //hang up leftovers of previous dials which keep the WAN Miniport port busy
    private void HangUpStaleConnections(string vpnName) {
      if (hRasConn != IntPtr.Zero) {
        HangUp(hRasConn);
        hRasConn = IntPtr.Zero;
      }
      foreach (var conn in EnumConnections()) {
        if (string.Equals(conn.szEntryName, vpnName, StringComparison.OrdinalIgnoreCase))
          HangUp(conn.hrasconn);
      }
    }

    private static bool IsElevated() {
      using (var identity = WindowsIdentity.GetCurrent())
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    //last resort: Windows keeps the port marked as in use until Remote Access Connection Manager is restarted
    private bool RestartRasMan() {
      //the restart drops every VPN and dial-up connection of the machine, so it can be switched off
      if (!mSettingsManager.FixStuckPort)
        return false;
      if (DateTime.UtcNow - lastRasManRestart < RasManRestartInterval)
        return false;
      lastRasManRestart = DateTime.UtcNow;
      try {
        var elevated = IsElevated();
        var startInfo = new ProcessStartInfo("cmd.exe", "/c net stop RasMan /y & net start RasMan") {
          UseShellExecute = !elevated,
          CreateNoWindow = true,
          WindowStyle = ProcessWindowStyle.Hidden
        };
        if (!elevated)
          startInfo.Verb = "runas";
        using (var process = Process.Start(startInfo)) {
          if (process == null)
            return false;
          if (!process.WaitForExit(60000)) {
            process.Kill();
            return false;
          }
          return process.ExitCode == 0;
        }
      }
      catch (Exception) {
        //UAC prompt was declined or service control is not allowed
        return false;
      }
    }

    private uint Dial(ref RASDIALPARAMS dialParams) {
      var ret = RasDial(IntPtr.Zero, null, ref dialParams, 0, IntPtr.Zero, out IntPtr conn);
      if (ret == 0) {
        hRasConn = conn;
      }
      else if (conn != IntPtr.Zero) {
        //the handle must be released even if dialing failed, otherwise the port stays in use (error 633)
        HangUp(conn);
      }
      return ret;
    }

    private uint DialWithRecovery(ref RASDIALPARAMS dialParams) {
      var ret = Dial(ref dialParams);
      if (ret != ERROR_PORT_NOT_AVAILABLE)
        return ret;

      HangUpStaleConnections(dialParams.szEntryName);
      ret = Dial(ref dialParams);
      if (ret != ERROR_PORT_NOT_AVAILABLE || !RestartRasMan())
        return ret;
      return Dial(ref dialParams);
    }

    private static int RunDialProcess(ProcessStartInfo startInfo) {
      using (var process = Process.Start(startInfo)) {
        if (!process.WaitForExit(60000)) {
          process.Kill();
          return -1;
        }
        return process.ExitCode;
      }
    }

    private string DisconnectFromVpn() {
      if (!TryBeginBusy()) {
        return BusyResult;
      }
      try {
        if (hRasConn != IntPtr.Zero) {
          uint ret = HangUp(hRasConn);
          hRasConn = IntPtr.Zero;
          if (ret == 0) {
            return null;
          }
          //else {
          //  return GetRasError(ret);
          //}
        }

        var vpnName = mSettingsManager.VpnConnectionName;
        var process = Process.Start(new ProcessStartInfo("rasdial.exe", $" \u0022{vpnName}\u0022 /disconnect") {
          RedirectStandardOutput = true,
          UseShellExecute = false,
          CreateNoWindow = true,
          WindowStyle = ProcessWindowStyle.Hidden
        });
        if (!process.WaitForExit(60000))
          process.Kill();
        return process.ExitCode == 0 ? null : "Error";
      }
      catch (Exception ex) {
        return ex.Message;
      }
      finally {
        EndBusy();
      }
    }

    private const string BusyResult = "Busy";
    private const string NoCredentialsResult = "No saved credentials";

    private string ConnectToVpn(bool allowDialog = true) {
      if (!TryBeginBusy()) return BusyResult;
      try {
        var vpnName = mSettingsManager.VpnConnectionName;
        var userName = mSettingsManager.UserName;
        var password = mSettingsManager.Password;

        var dialParams = new RASDIALPARAMS();
        dialParams.dwSize = Marshal.SizeOf(typeof(RASDIALPARAMS));
        dialParams.szEntryName = vpnName;
        dialParams.szUserName = userName;
        dialParams.szPassword = password;
        dialParams.szDomain = "";

        bool hasPassword = !string.IsNullOrEmpty(userName) && !string.IsNullOrEmpty(password);
        if (!hasPassword) {
          var ret = RasGetEntryDialParams(null, ref dialParams, ref hasPassword);
          if (ret != 0)
            return GetRasError(ret);
        }
        if (hasPassword && !string.IsNullOrEmpty(dialParams.szUserName)) {
          var ret = DialWithRecovery(ref dialParams);
          return ret == 0 ? null : GetRasError(ret);
        }
        else {
          ProcessStartInfo procStartInfo;
          if (!string.IsNullOrEmpty(userName) && !string.IsNullOrEmpty(password)) {
            var rasdialCommand = " " + '\u0022' + vpnName + '\u0022';
            rasdialCommand += " " + userName;
            rasdialCommand += " " + password;
            procStartInfo = new ProcessStartInfo("rasdial.exe", rasdialCommand);
          }
          else {
            if (!allowDialog)
              return NoCredentialsResult;
            var rasphoneCommand =" -d " + '\u0022' + vpnName + '\u0022';
            procStartInfo = new ProcessStartInfo("rasphone", rasphoneCommand);
          }

          procStartInfo.RedirectStandardOutput = true;
          procStartInfo.UseShellExecute = false;
          procStartInfo.CreateNoWindow = true;
          procStartInfo.WindowStyle = ProcessWindowStyle.Hidden;
          var exitCode = RunDialProcess(procStartInfo);
          //rasdial.exe returns RAS error code as exit code
          if (exitCode == ERROR_PORT_NOT_AVAILABLE) {
            HangUpStaleConnections(vpnName);
            exitCode = RunDialProcess(procStartInfo);
            if (exitCode == ERROR_PORT_NOT_AVAILABLE && RestartRasMan())
              exitCode = RunDialProcess(procStartInfo);
          }
          return exitCode == 0 ? null : "Error";
        }
      }
      catch (Exception ex) {
        return ex.Message;
      }
      finally {
        EndBusy();
      }
    }

    public void RestoreConnection(bool allowDialog = true) {
      if (manuallyDisconnected)
        return;
      if (!VpnIsConnected() && mSettingsManager.IsConnectionConfigured) {
        var error = ConnectToVpn(allowDialog);
        if (error != BusyResult)
          SetLastError(error == NoCredentialsResult ? "No saved credentials: retries are paused until they are saved." : error);
        if (error == NoCredentialsResult) {
          SuspendRetriesForCredentials();
          return; //not a failure of the connection
        }
        RecordAttempt(error);
        if (error != null && error != BusyResult && !failureNotified) {
          //said once per outage: network events repeat the attempt
          failureNotified = true;
          OnNotify?.Invoke("Failed to restore the VPN connection. " + error, true);
        }
      }
    }

    //why the last connection attempt failed; null after a success
    public string LastError { get; private set; }

    private void SetLastError(string error) {
      LastError = error;
      OnStatusChanged?.Invoke();
    }

    #region retries

    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(10);

    private readonly object retryLock = new object();
    private int failedAttempts;
    private DateTime nextRetryAt = DateTime.MinValue;
    //without saved credentials every retry fails: wait for a connection or for the settings to be saved
    private bool retriesNeedCredentials;

    private void SuspendRetriesForCredentials() {
      lock (retryLock) {
        if (retriesNeedCredentials)
          return;
        retriesNeedCredentials = true;
      }
      ConnectionLog.Warning("retries_suspended", new { connection = ConnectionName, reason = "no_saved_credentials" });
    }

    //back to a first retry after 30 s, e.g. once the VPN is up again or the settings change
    public void ResetRetrySchedule() {
      lock (retryLock) {
        failedAttempts = 0;
        nextRetryAt = DateTime.MinValue;
        retriesNeedCredentials = false;
      }
    }

    private void RecordAttempt(string error) {
      if (error == BusyResult)
        return; //another attempt is running, its own outcome counts
      if (error == null) {
        ResetRetrySchedule();
        return;
      }
      lock (retryLock) {
        failedAttempts++;
        var doublings = Math.Min(failedAttempts - 1, 10);
        var delay = TimeSpan.FromTicks(Math.Min(MaxRetryDelay.Ticks, FirstRetryDelay.Ticks << doublings));
        nextRetryAt = DateTime.Now + delay;
        ConnectionLog.Warning("connect_failed", new {
          connection = ConnectionName,
          attempt = failedAttempts,
          error,
          retryInSeconds = mSettingsManager.Reconnect && !manuallyDisconnected ? (int?)delay.TotalSeconds : null,
        });
      }
    }

    private string ConnectionName => mSettingsManager.VpnConnectionName;

    private bool IsRetryDue() {
      lock (retryLock)
        return failedAttempts > 0 && !retriesNeedCredentials && DateTime.Now >= nextRetryAt;
    }

    #endregion

    #region state tracking

    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(10);
    private readonly Timer watchdog;
    private readonly object stateLock = new object();
    private bool? lastConnected;
    private DateTime? lostAt; //set only for drops the user did not ask for
    private bool failureNotified;
    private volatile bool expectedDrop;

    //announces transitions; called on every network change and watchdog tick, so a drop without an event is still noticed
    private void TrackState() {
      var connected = VpnIsConnected();
      string message = null;
      var isWarning = false;
      lock (stateLock) {
        if (lastConnected == connected)
          return;
        var wasConnected = lastConnected == true;
        lastConnected = connected;
        if (connected) {
          failureNotified = false;
          LastError = null;
          ResetRetrySchedule();
          var outage = lostAt.HasValue ? DateTime.Now - lostAt.Value : (TimeSpan?)null;
          ConnectionLog.Info("connected", new { connection = ConnectionName, outageSeconds = (int?)outage?.TotalSeconds });
          if (outage.HasValue) {
            message = $"VPN connection restored after {Describe(outage.Value)}.";
            lostAt = null;
          }
        }
        else if (wasConnected && manuallyDisconnected) {
          ConnectionLog.Info("disconnected", new { connection = ConnectionName, reason = "manual" });
        }
        else if (wasConnected) {
          lostAt = DateTime.Now;
          if (expectedDrop) {
            ConnectionLog.Info("disconnected", new { connection = ConnectionName, reason = "health_check" });
          }
          else {
            ConnectionLog.Warning("connection_lost", new { connection = ConnectionName });
            isWarning = true;
            message = mSettingsManager.Reconnect ? "VPN connection lost. Reconnecting..." : "VPN connection lost.";
          }
        }
      }
      if (message != null)
        OnNotify?.Invoke(message, isWarning);
    }

    private static string Describe(TimeSpan span) {
      if (span.TotalMinutes < 1)
        return $"{(int)span.TotalSeconds} s";
      if (span.TotalHours < 1)
        return $"{(int)span.TotalMinutes} min";
      return $"{(int)span.TotalHours} h {span.Minutes} min";
    }

    #endregion

    #region tunnel health

    private const int HealthCheckTimeoutMs = 3000;
    private const int HealthCheckFailureLimit = 3;
    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromSeconds(30);
    private DateTime nextHealthCheckAt = DateTime.MinValue;

    private int watchdogRunning;
    private int healthFailures;
    private bool healthReconnectTried;
    private bool healthGivenUp;
    private string healthHost;
    private volatile bool healthResetRequested;

    //after giving up on a host the check stays quiet until it answers; a new host or re-enabling deserves a new try
    public void ResetHealthCheck() => healthResetRequested = true;

    private void ResetHealthState() {
      healthFailures = 0;
      healthReconnectTried = healthGivenUp = false;
    }

    private void WatchdogTick() {
      //a slow ping or dial must not let ticks pile up behind it
      if (Interlocked.Exchange(ref watchdogRunning, 1) != 0)
        return;
      try {
        TrackState();
        if (IsBusy || !mSettingsManager.IsConnectionConfigured)
          return;
        if (VpnIsConnected())
          CheckTunnelHealth();
        else if (mSettingsManager.Reconnect && !manuallyDisconnected && IsRetryDue())
          RestoreConnection(false); //never the rasphone dialog from the background
      }
      catch (Exception) {
        //the next tick tries again
      }
      finally {
        Volatile.Write(ref watchdogRunning, 0);
      }
    }

    private void CheckTunnelHealth() {
      var host = mSettingsManager.HealthCheckHost;
      if (healthResetRequested || host != healthHost) {
        healthResetRequested = false;
        healthHost = host;
        ResetHealthState();
        nextHealthCheckAt = DateTime.MinValue;
      }
      if (!mSettingsManager.HealthCheckEnabled || string.IsNullOrEmpty(host)) {
        ResetHealthState();
        return;
      }

      if (DateTime.Now < nextHealthCheckAt)
        return;
      nextHealthCheckAt = DateTime.Now + HealthCheckInterval;

      var ping = PingHost(host);
      if (ping.Success) {
        if (healthFailures > 0 || healthGivenUp)
          ConnectionLog.Info("health_check_recovered", new { connection = ConnectionName, host });
        ResetHealthState();
        return;
      }

      healthFailures++;
      if (healthGivenUp)
        return;
      ConnectionLog.Warning("health_check_failed", new { connection = ConnectionName, host, failures = healthFailures, error = ping.Error });
      if (healthFailures < HealthCheckFailureLimit)
        return;
      healthFailures = 0;

      //reconnecting did not help last time: the host itself is the likelier culprit
      if (healthReconnectTried) {
        healthGivenUp = true;
        ConnectionLog.Error("health_check_inconclusive", new { connection = ConnectionName, host });
        OnNotify?.Invoke($"{host} still does not answer after reconnecting. Check that it answers pings.", true);
        return;
      }

      var reconnect = mSettingsManager.Reconnect && !manuallyDisconnected;
      ConnectionLog.Error("tunnel_unresponsive", new { connection = ConnectionName, host, action = reconnect ? "reconnect" : "none" });
      OnNotify?.Invoke(reconnect
        ? $"The VPN is up but {host} does not answer. Reconnecting..."
        : $"The VPN is up but {host} does not answer.", true);
      if (!reconnect) {
        healthGivenUp = true; //said once; the next answer re-arms it
        return;
      }
      healthReconnectTried = true;
      //the drop caused by this hang-up is not news
      expectedDrop = true;
      try {
        if (DisconnectFromVpn() == null) {
          TrackState();
          RestoreConnection(false);
        }
      }
      finally {
        expectedDrop = false;
      }
    }

    //one ping, for the watchdog and for the Test button
    public static (bool Success, long RoundtripMs, string Error) PingHost(string host) {
      try {
        using (var ping = new Ping()) {
          var reply = ping.Send(host, HealthCheckTimeoutMs);
          if (reply.Status == IPStatus.Success)
            return (true, reply.RoundtripTime, null);
          return (false, 0, reply.Status == IPStatus.TimedOut ? "no reply" : reply.Status.ToString());
        }
      }
      catch (PingException ex) {
        return (false, 0, ex.InnerException?.Message ?? ex.Message);
      }
      catch (Exception ex) {
        return (false, 0, ex.Message);
      }
    }

    #endregion
  }
}
