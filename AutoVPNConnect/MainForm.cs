using sergiye.Common;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AutoVPNConnect {

  public partial class MainForm : Form {

    private readonly PersistentSettings settings;
    private readonly SettingsManager mSettingsManager;
    private readonly ConnectionManager mConnectionManager;
    private readonly NotifyIconAdv mNotifyIcon;
    private readonly ToolStripMenuItem menuItemAutoStart;
    private readonly ToolStripMenuItem menuItemReconnect;
    private readonly ToolStripMenuItem menuItemWriteLogs;
    private readonly ToolStripMenuItem menuItemConnect;
    private readonly Icon greenIcon;
    private readonly Icon redIcon;
    private readonly Icon yellowIcon;
    private readonly ToolTip statusToolTip = new ToolTip();
    private bool showApp;
    private bool loadingSettings;

    #region form decoration

    private const int SysMenuAboutId = 0x1;
    private const int SysMenuTopMost = 0x2;
    private const int SysMenuAppSite = 0x3;
    private const int SysMenuCheckUpdates = 0x4;

    protected override void OnHandleCreated(EventArgs e) {

      base.OnHandleCreated(e);

      var hSysMenu = WinApiHelper.GetSystemMenu(Handle, false);

      WinApiHelper.DeleteMenu(hSysMenu, WinApiHelper.SC_SIZE, WinApiHelper.MF_BY_COMMAND);
      // WinApiHelper.DeleteMenu(hSysMenu, WinApiHelper.SC_MINIMIZE, WinApiHelper.MF_BY_COMMAND);
      WinApiHelper.DeleteMenu(hSysMenu, WinApiHelper.SC_MAXIMIZE, WinApiHelper.MF_BY_COMMAND);

      uint menuIndex = 1;
      WinApiHelper.InsertMenu(hSysMenu, ++menuIndex, WinApiHelper.MF_BY_POSITION | WinApiHelper.MF_SEPARATOR, 0, string.Empty);
      var checkedAttr = TopMost ? WinApiHelper.MF_CHECKED : WinApiHelper.MF_UNCHECKED;
      WinApiHelper.InsertMenu(hSysMenu, ++menuIndex, WinApiHelper.MF_BY_POSITION | checkedAttr, SysMenuTopMost, "Always on top");
      WinApiHelper.InsertMenu(hSysMenu, ++menuIndex, WinApiHelper.MF_BY_POSITION, SysMenuAppSite, "Site");
      WinApiHelper.InsertMenu(hSysMenu, ++menuIndex, WinApiHelper.MF_BY_POSITION, SysMenuCheckUpdates, "Check for updates");
      WinApiHelper.InsertMenu(hSysMenu, ++menuIndex, WinApiHelper.MF_BY_POSITION, SysMenuAboutId, "About…");
    }

    protected override void WndProc(ref Message m) {

      base.WndProc(ref m);
      if (m.Msg == WinApiHelper.WM_SYS_COMMAND) {
        switch ((int)m.WParam) {
          case SysMenuAboutId:
            Updater.ShowAbout();
            break;
          case SysMenuCheckUpdates:
            Updater.CheckForUpdates(Updater.CheckUpdatesMode.AllMessages);
            break;
          case SysMenuAppSite:
            Updater.VisitAppSite();
            break;
          case SysMenuTopMost:
            ToggleTopMost();
            break;
        }
      }
      else if (m.Msg == WinApiHelper.WM_SHOWME) {
        SetAppVisible(true);
      }
    }

    private void ToggleTopMost() {
      TopMost = !TopMost;
      settings.SetValue("AlwaysOnTop", TopMost);
      var hSysMenu = WinApiHelper.GetSystemMenu(Handle, false);
      WinApiHelper.CheckMenuItem(hSysMenu, SysMenuTopMost, TopMost ? WinApiHelper.MF_CHECKED : WinApiHelper.MF_UNCHECKED);
    }

    private static bool DoSnap(int pos, int edge) {
      return Math.Abs(pos - edge) <= 50;
    }

    private void MainForm_ResizeEnd(object sender, EventArgs e) {
      var scn = Screen.FromPoint(Location);
      if (DoSnap(Left, scn.WorkingArea.Left)) Left = scn.WorkingArea.Left;
      if (DoSnap(Top, scn.WorkingArea.Top)) Top = scn.WorkingArea.Top;
      if (DoSnap(scn.WorkingArea.Right, Right)) Left = scn.WorkingArea.Right - Width;
      if (DoSnap(scn.WorkingArea.Bottom, Bottom)) Top = scn.WorkingArea.Bottom - Height;
    }

    #endregion form decoration

    public MainForm() {
      InitializeComponent();
      btnHealthTest.SetBounds(btnHealthTest.Left, txtHealthHost.Top - 1, btnHealthTest.Width, txtHealthHost.Height + 2);
      btnLog.Size = btnHealthTest.Size;

      Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
      greenIcon = Icon;
      Text = Updater.ApplicationTitle;

      // TaskbarProgressHelper.Handle = this.Handle;

      settings = new PersistentSettings();
      settings.Load();
      mSettingsManager = new SettingsManager(settings);
      //editable fields are loaded once: status updates must not duplicate the entry or overwrite unsaved input
      if (mSettingsManager.IsConnectionConfigured) {
        cmbConnections.Items.Add(mSettingsManager.VpnConnectionName);
        cmbConnections.SelectedIndex = 0;
      }
      textBoxUsername.Text = mSettingsManager.UserName;
      ConnectionLog.Enabled = mSettingsManager.WriteLogs;
      mConnectionManager = new ConnectionManager(ref mSettingsManager);
      mConnectionManager.OnStatusChanged += UpdateUI;

      var assembly = Assembly.GetExecutingAssembly();
      using (var st = assembly.GetManifestResourceStream("AutoVPNConnect.Resources.Red.ico")) {
        if (st != null) redIcon = new Icon(st);
      }
      using (var st = assembly.GetManifestResourceStream("AutoVPNConnect.Resources.Yellow.ico")) {
        if (st != null) yellowIcon = new Icon(st);
      }

      TopMost = settings.GetValue("AlwaysOnTop", false);
      if (mSettingsManager.IsConnectionConfigured == false) {
        lblConnectionStatus.Text = "Connection status: Disconnected";
      }

      menuItemAutoStart = new ToolStripMenuItem(cbxAutoStart.Text, null, (_, _) => { cbxAutoStart.Checked = !cbxAutoStart.Checked; });
      menuItemReconnect = new ToolStripMenuItem("Restore lost connection", null, menuReconnect_Click);
      menuItemConnect = new ToolStripMenuItem("Connect", null, btnToggle_Click);
      menuItemWriteLogs = new ToolStripMenuItem(cbxWriteLogs.Text, null, (_, _) => { cbxWriteLogs.Checked = !cbxWriteLogs.Checked; });
      btnToggle.Click += btnToggle_Click;
      mNotifyIcon = new NotifyIconAdv {
        ContextMenuStrip = new ContextMenuStrip(),
        Icon = yellowIcon ?? Icon,
      };
      mNotifyIcon.ContextMenuStrip.Items.AddRange(
        new ToolStripItem[] {
          new ToolStripMenuItem("Show/Hide", null, menuItemShowHide_Click),
          menuItemConnect,
          new ToolStripSeparator(),
          menuItemAutoStart,
          menuItemReconnect,
          new ToolStripSeparator(),
          menuItemWriteLogs,
          new ToolStripMenuItem("Connection log", null, (_, _) => OpenConnectionLog()),
          new ToolStripMenuItem("Site", null, (_, _) => Updater.VisitAppSite()),
          new ToolStripMenuItem("Check for updates", null, (_, _) => Updater.CheckForUpdates(Updater.CheckUpdatesMode.AllMessages)),
          new ToolStripMenuItem("About…", null, (_, _) => Updater.ShowAbout()),
          new ToolStripSeparator(),
          new ToolStripMenuItem("Exit", null, toolStripMenuItemExit_Click)
        }
      );

      mNotifyIcon.MouseDoubleClick += menuItemShowHide_Click;
      cbxAutoStart.Checked = mSettingsManager.AutoStartApp;
      cbxReconnect.Checked = mSettingsManager.Reconnect;
      loadingSettings = true;
      cbxFixStuckPort.Checked = mSettingsManager.FixStuckPort;
      cbxNotifications.Checked = mSettingsManager.NotificationsEnabled;
      cbxWriteLogs.Checked = menuItemWriteLogs.Checked = mSettingsManager.WriteLogs;
      cbxHealthCheck.Checked = mSettingsManager.HealthCheckEnabled;
      txtHealthHost.Text = mSettingsManager.HealthCheckHost;
      loadingSettings = false;
      statusToolTip.SetToolTip(cbxFixStuckPort,
        "When Windows keeps the VPN port in use (error 633), restart the RasMan service and dial again. " +
        "This drops every VPN and dial-up connection of the machine and asks for administrator rights.");
      statusToolTip.SetToolTip(cbxNotifications, "Balloons on the tray icon, so they need 'Run in background'.");
      statusToolTip.SetToolTip(cbxHealthCheck,
        "The VPN can read as connected while it carries nothing. Pinging a host behind it every " +
        "30 s tells; after three misses the VPN is reconnected when 'Restore lost connection' is on.");
      statusToolTip.SetToolTip(txtHealthHost, "A host that answers only through the VPN, e.g. an internal server or its IP.");
      mConnectionManager.OnNotify += ShowNotification;
      ConnectionLog.Info("app_started", new { version = assembly.GetName().Version.ToString() });
      if (mSettingsManager.Reconnect) {
        Task.Run(() => mConnectionManager.RestoreConnection());
      }

      var runInBackground = new UserOption("StartApplicationMinimized", false, cbxRunInBackground, settings);
      runInBackground.Changed += (_, _) => {
        mNotifyIcon.Visible = cbxRunInBackground.Checked;
      };
      showApp = !runInBackground.Value;
      mNotifyIcon.Visible = runInBackground.Value;

      ResizeEnd += MainForm_ResizeEnd;
      
      Updater.Subscribe(
        (message, isError) => {
          if (InvokeRequired)
            Invoke(new Action(() => MessageBox.Show(message, Updater.ApplicationName, MessageBoxButtons.OK, isError ? MessageBoxIcon.Warning : MessageBoxIcon.Information)));
          else
            MessageBox.Show(message, Updater.ApplicationName, MessageBoxButtons.OK, isError ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        },
        message => InvokeRequired
          ? (bool)Invoke(new Func<bool>(() => MessageBox.Show(this, message, Updater.ApplicationName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK))
          : MessageBox.Show(this, message, Updater.ApplicationName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK,
        () => toolStripMenuItemExit_Click(null, EventArgs.Empty),
        //the default replaces the executable without asking; off, the update is only offered
        autoUpdate: false
      );

      UpdateUI();

      //if (mSettingsManager.AutoStartApp && !mSettingsManager.Reconnect && !showApp) {
      //  //auto-connect on first start
      //  Task.Run(() => {
      //    mConnectionManager?.RestoreConnection();
      //  });
      //}
    }

    private void btnToggle_Click(object sender, EventArgs e) {
      btnToggle.Enabled = menuItemConnect.Enabled = false;
      mConnectionManager.ToggleConnection();
    }

    protected override void SetVisibleCore(bool value) {
      base.SetVisibleCore(showApp ? value : showApp);
    }
    
    private void comboBoxActiveVPNConnections_DropDown(object sender, EventArgs e) {
      cmbConnections.Items.Clear();
      var vpnConnections = ConnectionManager.GetActiveVpnConnections();
      foreach (var @interface in vpnConnections) {
        cmbConnections.Items.Add(@interface.Name);
      }
      if (cmbConnections.Items.Count == 0) {
        if (MessageBox.Show("Connect to a VPN first?", Updater.ApplicationTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) {
          Process.Start(new ProcessStartInfo("NCPA.cpl") { UseShellExecute = true });
        }
        else {
          var connectionName = mSettingsManager.VpnConnectionName;
          if (!connectionName.IsNullOrEmpty())
            cmbConnections.Items.Add(connectionName);
        }
      }
    }

    private void btnSaveSettings_Click(object sender, EventArgs e) {
      var vpnConnectionName = cmbConnections.Text;
      var userName = textBoxUsername.Text;
      var password = textBoxPassword.Text;

      if (vpnConnectionName.IsNullOrEmpty()) {
        MessageBox.Show("Connection is not configured", Updater.ApplicationTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
      }
      else {
        mSettingsManager.VpnConnectionName = vpnConnectionName;
        mSettingsManager.UserName = userName;
        mSettingsManager.Password = password;
        //the saved credentials may be what the retries were waiting for
        mConnectionManager.ResetRetrySchedule();

        MessageBox.Show("Settings successfully saved.\n" +
        $"{Updater.ApplicationTitle} will automatically connect to: " +
        vpnConnectionName + "\nIf this does not work, enter your username and password again.",
          Updater.ApplicationTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
      }
    }

    private void cbxAutoStart_CheckedChanged(object sender, EventArgs e) {
      menuItemAutoStart.Checked = mSettingsManager.AutoStartApp = cbxAutoStart.Checked;
    }

    private void cbxReconnect_CheckedChanged(object sender, EventArgs e) {
      mSettingsManager.Reconnect = cbxReconnect.Checked;
      menuItemReconnect.Checked = cbxReconnect.Checked;
      //a setting only: it permits restoring a lost connection, ticking it does not dial
    }

    private void UpdateUI() {

      if (InvokeRequired) {
        Invoke(new Action(UpdateUI));
        return;
      }

      var connectionName = mSettingsManager?.VpnConnectionName;
      var isConnecting = mConnectionManager?.IsBusy ?? false;
      var isConnected = mConnectionManager?.VpnIsConnected() ?? false;
      var isConnectedText = isConnecting ? "Busy" : isConnected ? "Connected" : "Disconnected";
      btnToggle.Text = isConnected ? "Disconnect" : "Connect";
      menuItemConnect.Text = isConnected ? "Force disconnect" : "Connect";
      btnToggle.Enabled = menuItemConnect.Enabled = !connectionName.IsNullOrEmpty() && !isConnecting;

      lblConnectionStatus.Text = "Connection status: " + isConnectedText;
      lblConnectionStatus.ForeColor = isConnecting ? Color.Blue: isConnected ? Color.Green : Color.Firebrick;

      //hidden while connecting and once connected, including a connection made outside the app
      var lastError = isConnected || isConnecting ? null : mConnectionManager?.LastError;
      lblLastError.Text = lastError ?? string.Empty;
      lblLastError.ForeColor = Color.Firebrick;
      statusToolTip.SetToolTip(lblLastError, lastError ?? string.Empty);

      Icon = mNotifyIcon.Icon = isConnecting ? yellowIcon : isConnected ? greenIcon : redIcon;
      // TaskbarProgressHelper.SetOverlay(Icon.Handle, this.Handle, "test");
      mNotifyIcon.Text = Updater.ApplicationTitle;
      if (!connectionName.IsNullOrEmpty()) {
        mNotifyIcon.Text += $"\n{connectionName} - {isConnectedText}";
      }
      //mNotifyIcon.BalloonTipTitle = Updater.ApplicationTitle;
      //mNotifyIcon.BalloonTipText = $"{Updater.ApplicationTitle} runs in background";
      //mNotifyIcon.ShowBalloonTip(1000);

      //if (!string.IsNullOrEmpty(mSettingsManager.Password))
      //  textBoxPassword.Text = mSettingsManager.Password;
    }

    //balloons belong to the tray icon, which is shown only with "Run in background"
    private void ShowNotification(string text, bool isWarning) {
      if (InvokeRequired) {
        BeginInvoke(new Action(() => ShowNotification(text, isWarning)));
        return;
      }
      if (!mSettingsManager.NotificationsEnabled || !mNotifyIcon.Visible)
        return;
      mNotifyIcon.BalloonTipTitle = Updater.ApplicationTitle + (isWarning ? " - warning" : "");
      mNotifyIcon.BalloonTipText = text;
      mNotifyIcon.ShowBalloonTip(5000);
    }

    private void cbxFixStuckPort_CheckedChanged(object sender, EventArgs e) {
      if (loadingSettings)
        return;
      mSettingsManager.FixStuckPort = cbxFixStuckPort.Checked;
    }

    private void cbxNotifications_CheckedChanged(object sender, EventArgs e) {
      if (loadingSettings)
        return;
      mSettingsManager.NotificationsEnabled = cbxNotifications.Checked;
    }

    private void cbxWriteLogs_CheckedChanged(object sender, EventArgs e) {
      if (loadingSettings)
        return;
      mSettingsManager.WriteLogs = menuItemWriteLogs.Checked = cbxWriteLogs.Checked;
      if (cbxWriteLogs.Checked)
        ConnectionLog.Enabled = true;
      else
        ConnectionLog.DisableAndDelete();
    }

    #region tunnel health check

    private void cbxHealthCheck_CheckedChanged(object sender, EventArgs e) {
      if (loadingSettings)
        return;
      mSettingsManager.HealthCheckEnabled = cbxHealthCheck.Checked;
      mConnectionManager.ResetHealthCheck();
      if (cbxHealthCheck.Checked)
        TestHealthHost();
      else
        ShowHealthResult(string.Empty, Color.Black);
    }

    private void txtHealthHost_Validated(object sender, EventArgs e) {
      var host = txtHealthHost.Text.Trim();
      if (host == mSettingsManager.HealthCheckHost)
        return;
      mSettingsManager.HealthCheckHost = host;
      mConnectionManager.ResetHealthCheck();
      if (cbxHealthCheck.Checked)
        TestHealthHost();
    }

    private void btnHealthTest_Click(object sender, EventArgs e) {
      TestHealthHost();
    }

    private async void TestHealthHost() {
      var host = txtHealthHost.Text.Trim();
      if (host.Length == 0) {
        ShowHealthResult("Enter a host that answers only through the VPN.", Color.Firebrick);
        txtHealthHost.Focus();
        return;
      }
      mSettingsManager.HealthCheckHost = host;
      btnHealthTest.Enabled = false;
      ShowHealthResult("Pinging...", Color.Blue);
      var result = await Task.Run(() => ConnectionManager.PingHost(host));
      var vpnUp = await Task.Run(() => mConnectionManager.VpnIsConnected());
      btnHealthTest.Enabled = true;

      //a host that answers with the VPN down proves nothing about the tunnel
      if (result.Success && !vpnUp)
        ShowHealthResult("Answers even without the VPN: pick a host reachable only through it.", Color.Firebrick);
      else if (result.Success)
        ShowHealthResult($"Answers through the VPN ({result.RoundtripMs} ms).", Color.Green);
      else if (!vpnUp)
        ShowHealthResult($"No answer ({result.Error}). Connect the VPN and test again.", Color.Firebrick);
      else
        ShowHealthResult($"No answer ({result.Error}).", Color.Firebrick);
    }

    private void ShowHealthResult(string text, Color color) {
      lblHealthResult.Text = text;
      lblHealthResult.ForeColor = color;
      statusToolTip.SetToolTip(lblHealthResult, text);
    }

    #endregion

    private void btnLog_Click(object sender, EventArgs e) {
      OpenConnectionLog();
    }

    private static void OpenConnectionLog() {
      if (!File.Exists(ConnectionLog.FilePath)) {
        var message = ConnectionLog.Enabled ? "No connection events have been recorded yet." : "Turn on 'Write logs' to record connection events.";
        MessageBox.Show(message,Updater.ApplicationTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return;
      }
      try {
        //notepad rather than the shell: .log may have no associated program
        Process.Start("notepad.exe", '"' + ConnectionLog.FilePath + '"');
      }
      catch (Exception ex) {
        MessageBox.Show($"Cannot open {ConnectionLog.FilePath}:{Environment.NewLine}{ex.Message}", Updater.ApplicationTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
      }
    }

    private void menuReconnect_Click(object sender, EventArgs e) {
      cbxReconnect.Checked = !cbxReconnect.Checked;
    }

    private void menuItemShowHide_Click(object sender, EventArgs e) {
      SetAppVisible(!showApp);
    }

    private void SetAppVisible(bool visible) {
      Visible = showApp = visible;
      if (Visible) {
        if (WindowState == FormWindowState.Minimized)
          WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
        //bool top = TopMost;
        //TopMost = true;
        //TopMost = top;
      }
    }

    private void toolStripMenuItemExit_Click(object sender, EventArgs e) {
      mNotifyIcon.Visible = false;
      Environment.Exit(0);
    }

    private void MainForm_Closing(object sender, FormClosingEventArgs e) {
      if (cbxRunInBackground.Checked) {
        showApp = false;
        Visible = false;
        e.Cancel = true;
      }
      // else {
      //   TaskbarProgressHelper.ClearOverlay();
      // }
    }
  }
}
