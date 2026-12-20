using OpenFileDialog = System.Windows.Forms.OpenFileDialog;
using SaveFileDialog = System.Windows.Forms.SaveFileDialog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Y2Kable.RemoteInput;

internal sealed record IrEdge(RemoteAction Action, bool Released, bool Repeat);
internal sealed class IrPressRouter
{
	public const int ReleaseGap = 350;

	private const int RepeatReleaseGap = 550;

	private const int InitialDelay = 450;

	private const int RepeatInterval = 150;

	private const int FreshSignalGap = 250;

	private string? heldCode;

	private RemoteAction? heldAction;

	private long lastSeen;

	private long started;

	private long lastRepeat;

	private bool continued;

	private bool Repeatable
	{
		get
		{
			RemoteAction? remoteAction = heldAction;
			if (remoteAction.HasValue)
			{
				RemoteAction valueOrDefault = remoteAction.GetValueOrDefault();
				return InputRouter.Repeats(valueOrDefault);
			}
			return false;
		}
	}

	private List<IrEdge> Expire(long now)
	{
		if (heldCode == null || now - lastSeen < (Repeatable ? 550 : 350))
		{
			return new List<IrEdge>();
		}
		return Reset();
	}

	public List<IrEdge> Receive(string code, RemoteAction? action, long now)
	{
		List<IrEdge> list = Expire(now);
		if (heldCode != null && heldCode != code && (!Repeatable || action != heldAction))
		{
			list.AddRange(Reset());
		}
		if (heldCode == null)
		{
			heldCode = code;
			heldAction = action;
			started = (lastRepeat = now);
			continued = false;
			if (action.HasValue)
			{
				RemoteAction valueOrDefault = action.GetValueOrDefault();
				list.Add(new IrEdge(valueOrDefault, Released: false, Repeat: false));
			}
		}
		else if (now > lastSeen)
		{
			continued = true;
		}
		lastSeen = now;
		list.AddRange(Tick(now));
		return list;
	}

	public List<IrEdge> Tick(long now)
	{
		List<IrEdge> list = Expire(now);
		if (Repeatable && continued && now - lastSeen <= 250 && now - started >= 450 && now - lastRepeat >= 150)
		{
			list.Add(new IrEdge(heldAction.Value, Released: false, Repeat: true));
			lastRepeat = now;
		}
		return list;
	}

	public List<IrEdge> Reset()
	{
		RemoteAction? remoteAction = heldAction;
		List<IrEdge> list;
		if (remoteAction.HasValue)
		{
			RemoteAction valueOrDefault = remoteAction.GetValueOrDefault();
			int num = 1;
			list = new List<IrEdge>(num);
			CollectionsMarshal.SetCount(list, num);
			CollectionsMarshal.AsSpan(list)[0] = new IrEdge(valueOrDefault, Released: true, Repeat: false);
		}
		else
		{
			list = new List<IrEdge>();
		}
		heldCode = null;
		heldAction = null;
		continued = false;
		return list;
	}
}
internal sealed class ProfileStore
{
	private readonly string folder;

	private readonly string bundledProfile;

	private string? selected;

	private string ActivePath => Path.Combine(folder, "last-profile.txt");

	private string SnapshotPath => Path.Combine(folder, "buttons.json");

	public string ProfileFolder => Path.Combine(folder, "Profiles");

	public string Name
	{
		get
		{
			if (selected != null)
			{
				return Path.GetFileNameWithoutExtension(selected);
			}
			return "Default";
		}
	}

	public ProfileStore(string? root = null, string? initialProfile = null)
	{
		folder = root ?? AppPaths.RemoteRoot;
		bundledProfile = initialProfile ?? Path.Combine(AppContext.BaseDirectory, "Initial Profile", "Default.json");
		Directory.CreateDirectory(ProfileFolder);
	}

	public Dictionary<string, RemoteAction> Load()
	{
		if (!File.Exists(ActivePath) && !File.Exists(SnapshotPath) && !Directory.EnumerateFiles(ProfileFolder, "*.json").Any() && File.Exists(bundledProfile))
		{
			return Import(bundledProfile);
		}
		if (File.Exists(ActivePath))
		{
			selected = File.ReadAllText(ActivePath).Trim();
			if (!string.IsNullOrWhiteSpace(selected) && !Path.IsPathRooted(selected)) selected = Path.GetFullPath(Path.Combine(folder, selected));
		}
		string text = ((!string.IsNullOrWhiteSpace(selected) && File.Exists(selected)) ? selected : SnapshotPath);
		Dictionary<string, RemoteAction> dictionary;
		try
		{
			dictionary = (File.Exists(text) ? Read(text) : new Dictionary<string, RemoteAction>());
		}
		catch when (File.Exists(text + ".bak"))
		{
			dictionary = Read(text + ".bak");
		}
		if (string.IsNullOrWhiteSpace(selected) || !File.Exists(selected))
		{
			selected = Path.Combine(ProfileFolder, "Default.json");
			Write(selected, dictionary);
			AtomicText(ActivePath, SelectionForDisk(selected));
		}
		return dictionary;
	}

	public void Save(Dictionary<string, RemoteAction> bindings)
	{
		Validate(new Settings(1, bindings));
		Write(selected ?? Path.Combine(ProfileFolder, "Default.json"), bindings);
		Write(SnapshotPath, bindings);
	}

	public void SaveAs(string path, Dictionary<string, RemoteAction> bindings)
	{
		Validate(new Settings(1, bindings));
		path = Path.GetFullPath(path);
		Write(path, bindings);
		Write(SnapshotPath, bindings);
		AtomicText(ActivePath, SelectionForDisk(path));
		selected = path;
	}
	private string SelectionForDisk(string path)
	{
		string relative = Path.GetRelativePath(folder, path);
		return relative.StartsWith(".." + Path.DirectorySeparatorChar) || Path.IsPathRooted(relative) ? path : relative;
	}

	public Dictionary<string, RemoteAction> Import(string path)
	{
		Dictionary<string, RemoteAction> dictionary = Read(path);
		string path2 = Path.Combine(ProfileFolder, Path.GetFileName(path));
		SaveAs(path2, dictionary);
		return dictionary;
	}

	private static Dictionary<string, RemoteAction> Read(string path)
	{
		Settings? settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
		Validate(settings);
		return settings.Bindings;
	}

	private static void Validate(Settings? saved)
	{
		if ((object)saved == null || saved.Version != 1 || saved.Bindings == null || saved.Bindings.Count > 256 || saved.Bindings.Any<KeyValuePair<string, RemoteAction>>((KeyValuePair<string, RemoteAction> x) => x.Key.Length != 10 || !x.Key.StartsWith("RCA:") || !uint.TryParse(x.Key.AsSpan(4), NumberStyles.HexNumber, null, out var _) || !Enum.IsDefined(x.Value)))
		{
			throw new IOException("Invalid remote profile.");
		}
	}

	private static void Write(string path, Dictionary<string, RemoteAction> bindings)
	{
		AtomicText(path, JsonSerializer.Serialize(new Settings(1, bindings), new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}

	private static void AtomicText(string path, string text)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		string text2 = path + ".tmp";
		File.WriteAllText(text2, text);
		if (File.Exists(path))
		{
			File.Replace(text2, path, path + ".bak");
		}
		else
		{
			File.Move(text2, path);
		}
	}
}
internal sealed record Settings(int Version, Dictionary<string, RemoteAction> Bindings);
internal sealed partial class MapperForm : Form
{
	private readonly ListView actions = new ListView
	{
		Dock = DockStyle.Fill,
		View = View.Details,
		FullRowSelect = true,
		MultiSelect = false,
		HideSelection = false
	};

	private readonly Button start = new Y2Button
	{
		Text = "Start remote",
		AutoSize = true
	};

	private readonly Button stop = new Y2Button
	{
		Text = "Stop remote",
		AutoSize = true,
		Enabled = false
	};

	private readonly Button learn = new Y2Button
	{
		Text = "Learn selected button",
		AutoSize = true,
		Enabled = false
	};

	private readonly Button forget = new Y2Button
	{
		Text = "Clear assignment",
		AutoSize = true
	};

	private readonly Button saveProfile = new Y2Button
	{
		Text = "Save Profile",
		AutoSize = true
	};

	private readonly Button loadProfile = new Y2Button
	{
		Text = "Load Profile",
		AutoSize = true
	};

	private readonly Label profile = new Label
	{
		AutoSize = true,
		Padding = new Padding(8, 8, 0, 0)
	};

	private readonly ProfileStore profiles = new ProfileStore();

	private readonly Label status = new Label
	{
		Dock = DockStyle.Fill,
		Text = "Choose Start remote when ready.",
		AutoEllipsis = true
	};

	private readonly Label received = new Label
	{
		Dock = DockStyle.Fill,
		Text = "No signal received yet.",
		AutoEllipsis = true
	};

	private readonly Label player = new Label
	{
		Dock = DockStyle.Fill,
		Text = "Remote is stopped.",
		AutoEllipsis = true
	};

	private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer
	{
		Interval = 50
	};

	private readonly IrPressRouter router = new IrPressRouter();

	private readonly string settingsPath = Path.Combine(AppPaths.RemoteRoot, "buttons.json");

	private Dictionary<string, RemoteAction> bindings = new Dictionary<string, RemoteAction>();

	private CancellationTokenSource? cancellation;

	private Task? worker;

	private RemoteAction? learning;

	private long armAfter;

	private long learnUntil;

	private long sequence;

	private long nextDiscovery;

	private long lastPacketAt;

	private nint target;

	private bool closing;

	private bool live;

	private bool blockedLoad;

	private string lastCode = "";

	private readonly CheckBox startWithWindows = new CheckBox
	{
		Text = "Start with Windows",
		AutoSize = true
	};

	private readonly Label startupHint = new Label
	{
		AutoSize = true,
		Padding = new Padding(8, 4, 0, 0)
	};

	private readonly StartupSettings startupSettings = new StartupSettings();

	private readonly NotifyIcon tray = new NotifyIcon
	{
		Icon = null,
		Text = "Y2Ksettings",
		Visible = true
	};

	private readonly System.Windows.Forms.Timer showTimer = new System.Windows.Forms.Timer
	{
		Interval = 500
	};

	private StartupOptions startupOptions = new StartupOptions();

	private bool configuringStartup;

	private int sessionGeneration;

	private string lastRuntimeState = "";

	internal string? ExitRequestDescription { get; private set; }

	public MapperForm(bool startInTray = false, EventWaitHandle? showRequest = null, EventWaitHandle? exitRequest = null)
	{
		MapperForm mapperForm = this;
        using (var stream = typeof(MapperForm).Assembly.GetManifestResourceStream("Y2Ksettings.Settings.ico"))
            Icon = new Icon(stream!);
        tray.Icon = Icon;
		Text = "Y2Ksettings";
		base.ClientSize = new Size(780, 740);
		MinimumSize = new Size(700, 580);
		base.StartPosition = FormStartPosition.CenterScreen;
		Font = new Font("Segoe UI", 11f);
		BackColor = Color.FromArgb(40, 46, 51);
		ForeColor = Color.White;
		if (startInTray)
		{
			base.ShowInTaskbar = false;
			base.WindowState = FormWindowState.Minimized;
			base.Opacity = 0.0;
		}
		TableLayoutPanel tableLayoutPanel = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			Padding = new Padding(12),
			ColumnCount = 1,
			RowCount = 8
		};
		int[] array = new int[8] { 90, 45, 45, 40, -1, 32, 32, 58 };
		foreach (int num in array)
		{
			tableLayoutPanel.RowStyles.Add(new RowStyle(num == -1 ? SizeType.Percent : SizeType.AutoSize, num == -1 ? 100 : 0));
		}
		tableLayoutPanel.Controls.Add(new Label
		{
			Dock = DockStyle.Fill,
			AutoSize = true, Margin = new Padding(0,0,0,8),
			Text = "IR remote\nFLIRC USB support is built in. No separate FLIRC software is needed for Y2Kable.\nYour saved buttons load automatically. Closing this window keeps the remote running."
		}, 0, 0);
		FlowLayoutPanel flowLayoutPanel = new FlowLayoutPanel
		{
			Dock = DockStyle.Top, AutoSize = true, WrapContents = true
		};
		flowLayoutPanel.Controls.AddRange(start, stop, saveProfile, loadProfile, profile);
		tableLayoutPanel.Controls.Add(flowLayoutPanel, 0, 1);
		FlowLayoutPanel flowLayoutPanel2 = new FlowLayoutPanel
		{
			Dock = DockStyle.Top, AutoSize = true, WrapContents = true
		};
		flowLayoutPanel2.Controls.AddRange(learn, forget);
		tableLayoutPanel.Controls.Add(flowLayoutPanel2, 0, 2);
		Button[] array2 = new Button[6] { start, stop, learn, forget, saveProfile, loadProfile };
		foreach (Button obj in array2)
		{
			obj.ForeColor = Color.Black;
			obj.BackColor = Color.FromArgb(210, 216, 219);
		}
		actions.Columns.Add("Y2Kable action", 300);
		actions.Columns.Add("Remote button", 380);
		actions.BackColor = Color.FromArgb(52, 59, 65);
		actions.ForeColor = Color.White;
		FlowLayoutPanel flowLayoutPanel3 = new FlowLayoutPanel
		{
			Dock = DockStyle.Top, AutoSize = true, WrapContents = true
		};
		flowLayoutPanel3.Controls.AddRange(startWithWindows, startupHint);
		tableLayoutPanel.Controls.Add(flowLayoutPanel3, 0, 3);
		actions.MinimumSize=new Size(0,180);
        foreach(var label in new[]{received,player,status}){label.AutoSize=true;label.Dock=DockStyle.Top;label.Margin=new Padding(0,4,0,4);}
        tableLayoutPanel.SizeChanged+=(_,_)=>{foreach(Control c in tableLayoutPanel.Controls)if(c is Label)c.MaximumSize=new Size(Math.Max(100,tableLayoutPanel.ClientSize.Width-24),0);};
		tableLayoutPanel.Controls.Add(actions, 0, 4);
		tableLayoutPanel.Controls.Add(received, 0, 5);
		tableLayoutPanel.Controls.Add(player, 0, 6);
		tableLayoutPanel.Controls.Add(status, 0, 7);
		base.Controls.Add(tableLayoutPanel);
        SetupModules();
		LoadSettings();
		RefreshRows();
		start.Click += delegate
		{
			if (!AppPaths.Testing) mapperForm.Begin();
		};
		stop.Click += async delegate
		{
			await mapperForm.End();
		};
		learn.Click += delegate
		{
			mapperForm.Learn();
		};
		forget.Click += delegate
		{
			mapperForm.Forget();
		};
		saveProfile.Click += delegate
		{
			mapperForm.SaveProfile();
		};
		loadProfile.Click += delegate
		{
			mapperForm.LoadProfile();
		};
		timer.Tick += delegate
		{
			mapperForm.Tick();
		};
		ContextMenuStrip contextMenuStrip = new ContextMenuStrip
		{
			Items =
			{
				{
					"Open Settings",
					(Image?)null,
					(EventHandler?)delegate
					{
						mapperForm.ShowSettings();
					}
				},
				{
					"Start remote",
					(Image?)null,
					(EventHandler?)delegate
					{
						if (!AppPaths.Testing) mapperForm.Begin();
					}
				},
				{
					"Stop remote",
					(Image?)null,
					(EventHandler?)async delegate
					{
						await mapperForm.End();
					}
				},
				(ToolStripItem)new ToolStripSeparator(),
				{
					"Exit",
					(Image?)null,
					(EventHandler?)async delegate
					{
						if (!mapperForm.closing)
						{
							mapperForm.ExitRequestDescription = "Exit selected from tray";
							mapperForm.closing = true;
							await mapperForm.End();
							mapperForm.Close();
						}
					}
				}
			}
		};
        contextMenuStrip.Items.Insert(contextMenuStrip.Items.Count - 2, new ToolStripMenuItem("Open Settings log", null, (_, _) => {
            try {
                var open = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
                open.ArgumentList.Add(SettingsCrashLog.LogPath);
                Process.Start(open);
            } catch (Exception ex) { tray.ShowBalloonTip(7000, "Settings log", ex.Message, ToolTipIcon.Warning); }
        }));
		SetupTunarrRecovery(contextMenuStrip);
		tray.ContextMenuStrip = contextMenuStrip;
		tray.MouseClick += delegate(object? sender, MouseEventArgs e)
		{
			if(e.Button == MouseButtons.Left) mapperForm.ShowSettings();
		};
		startWithWindows.CheckedChanged += delegate
		{
			mapperForm.ChangeStartup();
		};
		showTimer.Tick += async delegate
		{
			if ((exitRequest?.WaitOne(0) ?? false) && !mapperForm.closing)
			{
				mapperForm.ExitRequestDescription = "Settings received an exit request";
				mapperForm.closing = true;
				await mapperForm.End();
				mapperForm.Close();
			}
			else if (showRequest?.WaitOne(0) ?? false)
			{
				mapperForm.ShowSettings();
			}
		};
		base.Shown += delegate
		{
			if (startInTray)
			{
				mapperForm.Hide();
				mapperForm.Opacity = 1.0;
			}
			if (!AppPaths.Testing) mapperForm.InitializeStartup();
			mapperForm.showTimer.Start();
			if (!AppPaths.Testing) mapperForm.Begin();
		};
		base.FormClosing += delegate(object? _, FormClosingEventArgs e)
		{
			if (e.CloseReason == CloseReason.UserClosing && !mapperForm.closing)
			{
				e.Cancel = true;
				// Finish the canceled close before changing taskbar/window handles.
				// Changing ShowInTaskbar after Hide can recreate and re-show the form.
				showRequest?.Reset();
				mapperForm.BeginInvoke((Action)(()=>{
					if(mapperForm.IsDisposed||mapperForm.closing)return;
					mapperForm.ShowInTaskbar = false;
					mapperForm.Hide();
				}));
			}
			else
			{
				mapperForm.cancellation?.Cancel();
			}
		};
		base.FormClosed += delegate
		{
			mapperForm.showTimer.Stop();
			mapperForm.showTimer.Dispose();
			mapperForm.timer.Stop();
			mapperForm.tray.Visible = false;
			mapperForm.tray.Dispose();
		};
	}

	private void ShowSettings()
	{
		if (!closing)
		{
			base.ShowInTaskbar = true;
			base.Opacity = 1.0;
			Show();
			base.WindowState = FormWindowState.Normal;
			Activate();
		}
	}

	private void InitializeStartup()
	{
		configuringStartup = true;
		try
		{
			startupOptions = startupSettings.Load();
			StartupRegistration.Apply(startupOptions.StartWithWindows, Environment.ProcessPath);
			startupSettings.Save(startupOptions);
			bool flag = StartupRegistration.DisabledByWindows();
			startWithWindows.Checked = startupOptions.StartWithWindows && !flag;
			startupHint.Text = (flag ? "Disabled in Windows Startup Apps." : "Starts quietly in the notification area.");
		}
		catch (Exception ex)
		{
			startWithWindows.Checked = false;
			startupHint.Text = "Could not set startup: " + ex.Message;
		}
		finally
		{
			configuringStartup = false;
		}
	}

	private void ChangeStartup()
	{
		if (configuringStartup)
		{
			return;
		}
		try
		{
			StartupOptions startupOptions = new StartupOptions(startWithWindows.Checked);
			StartupRegistration.Apply(startupOptions.StartWithWindows, Environment.ProcessPath, explicitChoice: true);
			startupSettings.Save(startupOptions);
			this.startupOptions = startupOptions;
			startupHint.Text = (startupOptions.StartWithWindows ? "Starts quietly in the notification area." : "Open Settings yourself when needed.");
		}
		catch (Exception ex)
		{
			try
			{
				StartupRegistration.Apply(this.startupOptions.StartWithWindows, Environment.ProcessPath);
			}
			catch
			{
			}
			configuringStartup = true;
			startWithWindows.Checked = this.startupOptions.StartWithWindows;
			configuringStartup = false;
			startupHint.Text = "Could not save startup: " + ex.Message;
		}
	}

	private void RuntimeState(bool connected, string message)
	{
		NotifyIcon notifyIcon = tray;
		object text;
		if (!connected)
		{
			CancellationTokenSource? cancellationTokenSource = cancellation;
			text = ((cancellationTokenSource != null && !cancellationTokenSource.IsCancellationRequested) ? "Y2Ksettings - waiting for receiver" : "Y2Ksettings - stopped");
		}
		else
		{
			text = "Y2Ksettings - ready";
		}
		notifyIcon.Text = (string)text;
		int processId = Environment.ProcessId;
		CancellationTokenSource? cancellationTokenSource2 = cancellation;
		string text2 = JsonSerializer.Serialize(new
		{
			ProcessId = processId,
			Connected = connected,
			ListeningRequested = (cancellationTokenSource2 != null && !cancellationTokenSource2.IsCancellationRequested),
			Profile = profiles.Name,
			Buttons = bindings.Count,
			Message = message
		});
		if (text2 == lastRuntimeState)
		{
			return;
		}
		try
		{
			File.WriteAllText(Path.Combine(profiles.ProfileFolder, "..", "runtime-status.json"), text2);
			lastRuntimeState = text2;
		}
		catch
		{
		}
	}

	private void ReceiverState(bool connected, string message)
	{
		SendEdges(router.Reset());
		live = connected;
		learning = null;
		learn.Text = "Learn selected button";
		learn.Enabled = connected;
		Button button = stop;
		CancellationTokenSource? cancellationTokenSource = cancellation;
		button.Enabled = cancellationTokenSource != null && !cancellationTokenSource.IsCancellationRequested;
		start.Enabled = !stop.Enabled && !blockedLoad;
		if (connected)
		{
			timer.Start();
			status.Text = ((bindings.Count > 0) ? $"Ready · {bindings.Count} saved buttons loaded. Use the remote with Y2Kable in front." : "Ready. Select an action and learn its remote button.");
		}
		else
		{
			timer.Stop();
			player.Text = "Receiver disconnected or stopped.";
			status.Text = message;
		}
		RuntimeState(connected, message);
	}

	private static string Label(RemoteAction action)
	{
		switch (action)
		{
		case RemoteAction.VolumeUp:
			return "Volume up";
		case RemoteAction.VolumeDown:
			return "Volume down";
		case RemoteAction.ChannelUp:
			return "Channel up";
		case RemoteAction.ChannelDown:
			return "Channel down";
		case RemoteAction.LastChannel:
			return "Last channel";
		case RemoteAction.QuickMenu:
			return "Quick menu";
		case RemoteAction.Crop43:
			return "Toggle 4:3 crop";
		case RemoteAction.ForgetSeries:
            return "Forget series from Resume Series";
        case RemoteAction.Aux:
			return "INPUT · TV / Station / Disc";
		case RemoteAction.Select:
			return "OK / Select";
		case RemoteAction.Back:
			return "Back / hold to leave On Demand";
		case RemoteAction.Pause:
			return "Play / Pause";
		case RemoteAction.Rewind:
			return "Back 10 seconds";
		case RemoteAction.Live:
			return "Return to LIVE";
		case RemoteAction.Power:
			return "Y2Kable power";
		case RemoteAction.Digit0:
		case RemoteAction.Digit1:
		case RemoteAction.Digit2:
		case RemoteAction.Digit3:
		case RemoteAction.Digit4:
		case RemoteAction.Digit5:
		case RemoteAction.Digit6:
		case RemoteAction.Digit7:
		case RemoteAction.Digit8:
		case RemoteAction.Digit9:
			return "Number " + (int)(action - 21);
		default:
			return action.ToString();
		}
	}

	private void LoadSettings()
	{
		try
		{
			bindings = profiles.Load();
			profile.Text = profiles.Name;
			status.Text = $"Loaded {bindings.Count} saved buttons. Receiver will start automatically.";
		}
		catch (Exception ex)
		{
			blockedLoad = true;
			status.Text = "Could not load assignments: " + ex.Message;
			start.Enabled = false;
		}
	}

	private static bool ValidCode(string code)
	{
		uint result;
		if (code.Length == 10 && code.StartsWith("RCA:"))
		{
			return uint.TryParse(code.AsSpan(4), NumberStyles.HexNumber, null, out result);
		}
		return false;
	}

	private bool Save(Dictionary<string, RemoteAction> next)
	{
		try
		{
			profiles.Save(next);
			bindings = next;
			RefreshRows();
			return true;
		}
		catch (Exception ex)
		{
			status.Text = "Assignment was not saved: " + ex.Message;
			return false;
		}
	}

	private void SaveProfile()
	{
		if (blockedLoad)
		{
			status.Text = "Load a readable profile before saving.";
			return;
		}
		using SaveFileDialog saveFileDialog = new SaveFileDialog
		{
			Title = "Save remote profile",
			Filter = "Y2Kable remote profile (*.json)|*.json",
			InitialDirectory = profiles.ProfileFolder,
			FileName = profiles.Name + ".json"
		};
		if (saveFileDialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		try
		{
			profiles.SaveAs(saveFileDialog.FileName, bindings);
			profile.Text = profiles.Name;
			status.Text = "Profile saved. Button changes will save automatically.";
		}
		catch (Exception ex)
		{
			status.Text = "Could not save profile: " + ex.Message;
		}
	}

	private void LoadProfile()
	{
		using OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Title = "Load remote profile",
			Filter = "Y2Kable remote profile (*.json)|*.json",
			InitialDirectory = profiles.ProfileFolder
		};
		if (openFileDialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		try
		{
			Dictionary<string, RemoteAction> dictionary = profiles.Import(openFileDialog.FileName);
			SendEdges(router.Reset());
			learning = null;
			learn.Text = "Learn selected button";
			bindings = dictionary;
			blockedLoad = false;
			start.Enabled = !live;
			profile.Text = profiles.Name;
			RefreshRows();
			status.Text = $"Loaded {bindings.Count} buttons. This profile will load next time too.";
		}
		catch (Exception ex)
		{
			status.Text = "Could not load profile; current buttons kept. " + ex.Message;
		}
	}

	private void RefreshRows()
	{
		RemoteAction? remoteAction = Selected();
		actions.BeginUpdate();
		actions.Items.Clear();
		RemoteAction[] values = Enum.GetValues<RemoteAction>();
		foreach (RemoteAction action in values)
		{
			IEnumerable<string> enumerable = from x in bindings
				where x.Value == action
				select x.Key;
			ListViewItem listViewItem = new ListViewItem(new string[2]
			{
				Label(action),
				enumerable.Any() ? string.Join(", ", enumerable) : "Not assigned"
			})
			{
				Tag = action
			};
			actions.Items.Add(listViewItem);
			if (remoteAction == action)
			{
				listViewItem.Selected = true;
			}
		}
		actions.EndUpdate();
	}

	private RemoteAction? Selected()
	{
		if (actions.SelectedItems.Count != 1)
		{
			return null;
		}
		return (RemoteAction)actions.SelectedItems[0].Tag;
	}

	private void Learn()
	{
		if (live)
		{
			RemoteAction? remoteAction = Selected();
			if (remoteAction.HasValue)
			{
				RemoteAction valueOrDefault = remoteAction.GetValueOrDefault();
				SendEdges(router.Reset());
				learning = valueOrDefault;
				armAfter = Environment.TickCount64 + 400;
				learnUntil = armAfter + 15000;
				learn.Text = "Waiting for button…";
				status.Text = "Press the remote button for " + Label(valueOrDefault) + ".";
				return;
			}
		}
		status.Text = "Select an action first.";
	}

	private void Forget()
	{
		if (blockedLoad)
		{
			return;
		}
		RemoteAction? remoteAction = Selected();
		if (remoteAction.HasValue)
		{
			RemoteAction action = remoteAction.GetValueOrDefault();
			learning = null;
			learn.Text = "Learn selected button";
			SendEdges(router.Reset());
			if (Save(bindings.Where<KeyValuePair<string, RemoteAction>>((KeyValuePair<string, RemoteAction> x) => x.Value != action).ToDictionary()))
			{
				status.Text = "Assignment cleared for " + Label(action) + ".";
			}
		}
	}

	private void Ui(Action action)
	{
		if (!base.IsDisposed && base.IsHandleCreated)
		{
			try
			{
				BeginInvoke(action);
			}
			catch (InvalidOperationException)
			{
			}
		}
	}

	private void Begin()
	{
		if (closing)
		{
			return;
		}
		Task task = worker;
		if ((task != null && !task.IsCompleted) || blockedLoad)
		{
			return;
		}
		cancellation?.Dispose();
		cancellation = new CancellationTokenSource();
		CancellationToken token = cancellation.Token;
		int generation = ++sessionGeneration;
		start.Enabled = false;
		stop.Enabled = true;
		status.Text = "Opening FLIRC…";
		RuntimeState(connected: false, "Opening FLIRC");
		worker = Task.Run(delegate
		{
			ReceiverSession.Run(new FlircReceiver(), FlircReceiver.BusyApplication, token, delegate(bool connected, string message)
			{
				Ui(delegate
				{
					if (generation == sessionGeneration && (!connected || !token.IsCancellationRequested))
					{
						ReceiverState(connected, message);
					}
				});
			}, delegate(string[] codes, long at)
			{
				Ui(delegate
				{
					if (generation == sessionGeneration)
					{
						Packet(codes, at);
					}
				});
			});
		});
	}

	private void Packet(string[] codes, long at)
	{
		if (!live)
		{
			return;
		}
		CancellationTokenSource? cancellationTokenSource = cancellation;
		if (cancellationTokenSource == null || cancellationTokenSource.IsCancellationRequested || Environment.TickCount64 - at > 700)
		{
			return;
		}
		lastPacketAt = at;
		if (codes.Length == 0)
		{
			received.Text = "Infrared received; no complete supported code in this packet.";
			return;
		}
		for (int i = 0; i < codes.Length; i++)
		{
			string text = (lastCode = codes[i]);
			received.Text = "Received " + text + (bindings.TryGetValue(text, out var value) ? (" → " + Label(value)) : " · unassigned");
			RemoteAction? remoteAction = learning;
			if (remoteAction.HasValue)
			{
				RemoteAction valueOrDefault = remoteAction.GetValueOrDefault();
				if (at < armAfter)
				{
					continue;
				}
				learning = null;
				learn.Text = "Learn selected button";
				if (bindings.TryGetValue(text, out var value2) && value2 != valueOrDefault)
				{
					status.Text = "That button already controls " + Label(value2) + ". Clear its assignment first to move it.";
				}
				else
				{
					Dictionary<string, RemoteAction> next = new Dictionary<string, RemoteAction>(bindings) { [text] = valueOrDefault };
					if (Save(next))
					{
						status.Text = "Saved " + Label(valueOrDefault) + ". Select another action, or bring Y2Kable to the front to use it.";
					}
				}
				router.Reset();
				router.Receive(text, null, at);
			}
			else
			{
				SendEdges(router.Receive(text, bindings.TryGetValue(text, out var value3) ? new RemoteAction?(value3) : ((RemoteAction?)null), at));
			}
		}
	}

	private void Tick()
	{
		long tickCount = Environment.TickCount64;
		SendEdges(router.Tick(tickCount));
		RemoteAction? remoteAction = learning;
		if (remoteAction.HasValue && tickCount >= learnUntil)
		{
			learning = null;
			learn.Text = "Learn selected button";
			status.Text = "No button learned. Try Learn selected button again when ready.";
		}
		if (tickCount >= nextDiscovery)
		{
			nextDiscovery = tickCount + 1500;
			List<nint> list = MapperConnection.Players();
			List<nint> list2 = list.Where(DirectIrConnection.Supported).Where(ViewerSettings.Matches).ToList();
			nint num = ((list2.Count == 1) ? list2[0] : 0);
			if (num != target)
			{
				SendEdges(router.Reset());
				target = num;
			}
			player.Text = ((list2.Count > 1) ? "More than one Y2Kable is open. Keep one player open." : ((target != 0) ? "Y2Kable connected · remote buttons bring it to the front." : ((list.Count > 0) ? "Restart Y2Kable to load its IR connection." : "Open Y2Kable when you’re ready to use the remote.")));
		}
	}

	private void SendEdges(IEnumerable<IrEdge> edges)
	{
		foreach (IrEdge edge in edges)
		{
			if (StationVolume.TryRoute(edge)) continue;
			if (target != 0)
			{
				DirectIrConnection.Send(target, base.Handle, new DirectIrCommand(++sequence, edge.Action, edge.Released, edge.Repeat));
			}
		}
	}

	private async Task End()
	{
		SendEdges(router.Reset());
		learning = null;
		cancellation?.Cancel();
		Button button = stop;
		bool enabled = (learn.Enabled = false);
		button.Enabled = enabled;
		if (worker != null)
		{
			await worker;
		}
		ReceiverState(connected: false, "Stopped. Your assignments are saved.");
	}
}
internal interface IRemoteReceiver
{
	void Open();

	string[]? Poll();

	void Close();
}
internal sealed class FlircReceiver : IRemoteReceiver
{
	private Mutex? ownership;

	private bool acquired;

	private Sdk.Packet packet = new Sdk.Packet
	{
		Buffer = new ushort[256]
	};

	public void Open()
	{
		ownership = new Mutex(initiallyOwned: false, "Local\\Y2Kable.IRCapture");
		try
		{
			acquired = ownership.WaitOne(0);
		}
		catch (AbandonedMutexException)
		{
			acquired = true;
		}
		if (!acquired)
		{
			throw new IOException("Another capture tool is using FLIRC.");
		}
		Sdk.Open();
	}

	public string[]? Poll()
	{
		int num = Sdk.fl_ir_packet_poll(ref packet);
		Sdk.Check(num, "Read infrared");
		if (num != 1 || packet.Length > 256)
		{
			return null;
		}
		return (from x in Decoder.Read(packet.Buffer.Take(packet.Length).ToArray())
			select x.Code).Distinct().ToArray();
	}

	public void Close()
	{
		try
		{
			if (acquired)
			{
				Sdk.Restore();
			}
		}
		finally
		{
			if (acquired)
			{
				ownership.ReleaseMutex();
			}
			acquired = false;
			ownership?.Dispose();
			ownership = null;
		}
	}

	public static string? BusyApplication()
	{
		string[] array = new string[] { "Flirc", "flirc_util", "Y2Kable.RemoteMapper", "Y2Kable.IRCapture", "Y2Kable.IRMapper" };
		foreach (string text in array)
		{
			Process[] processesByName = Process.GetProcessesByName(text);
			bool flag = processesByName.Length != 0;
			Process[] array2 = processesByName;
			for (int j = 0; j < array2.Length; j++)
			{
				array2[j].Dispose();
			}
			if (flag)
			{
				return "Close " + text + " to let Y2Kable Remote connect.";
			}
		}
		string pending = Path.Combine(PortableDataPaths.LocalData(), "Y2Kable.IRMapper", "receiver-recovery.txt");
		if (File.Exists(pending)) return "The original Remote needs to finish receiver recovery. Reopen it and exit it cleanly before switching.";
		return null;
	}
}
internal static class ReceiverSession
{
	public static void Run(IRemoteReceiver receiver, Func<string?> busy, CancellationToken token, Action<bool, string> state, Action<string[], long> packet, int retryMs = 5000)
	{
		while (!token.IsCancellationRequested)
		{
			string text = null;
			bool flag = false;
			try
			{
				string text2 = busy();
				if (text2 != null)
				{
					throw new IOException(text2);
				}
				flag = true;
				receiver.Open();
				if (!token.IsCancellationRequested)
				{
					state(arg1: true, "Ready");
				}
				while (!token.IsCancellationRequested)
				{
					string[] array = receiver.Poll();
					if (array != null)
					{
						packet(array, Environment.TickCount64);
					}
					else
					{
						token.WaitHandle.WaitOne(5);
					}
				}
			}
			catch (Exception ex)
			{
				text = ex.Message;
			}
			finally
			{
				if (flag)
				{
					try
					{
						receiver.Close();
					}
					catch (Exception ex2)
					{
						text = ((text == null) ? "" : (text + " ")) + ex2.Message;
					}
				}
			}
			state(arg1: false, (!token.IsCancellationRequested) ? ("Waiting for FLIRC; retrying automatically. " + text) : ((text == null) ? "Stopped. Your assignments are saved." : ("Stopped. Reconnect FLIRC to restore its receiver mode. " + text)));
			if (token.WaitHandle.WaitOne(retryMs))
			{
				break;
			}
		}
	}
}
internal static class Sdk
{
	public struct Packet
	{
		[MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
		public ushort[] Buffer;

		public ushort Length;

		public ushort Elapsed;
	}

	private static readonly string RecoveryPath = Path.Combine(AppPaths.RemoteRoot, "receiver-recovery.txt");

	public static int SavedDebugPipe { get; private set; } = -1;

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern nint fl_lib_version();

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern int fl_open_device(uint vendor, [MarshalAs(UnmanagedType.LPStr)] string manufacturer);

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern int fl_open_device_alt(uint vendor, [MarshalAs(UnmanagedType.LPStr)] string manufacturer);

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern void fl_close_device();

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern int fl_usb_iface_en(int mode, byte enabled);

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern int fl_ir_packet_poll(ref Packet packet);

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern int fl_get_debug_pipe(uint pipe);

	[DllImport("libflirc.dll", CallingConvention = CallingConvention.Cdecl)]
	public static extern int fl_set_debug_pipe(uint pipe, byte enabled);

	public static void Check(int value, string operation)
	{
		if (value < 0)
		{
			throw new IOException(operation + " failed (" + value + ").");
		}
	}

	public static void Open()
	{
		if (File.Exists(RecoveryPath))
		{
			Restore();
		}
		int num = fl_open_device(8352u, "flirc.tv");
		if (num != 2)
		{
			fl_close_device();
			throw new IOException("FLIRC is unavailable or is not in normal firmware mode (" + num + ").");
		}
		try
		{
			SavedDebugPipe = fl_get_debug_pipe(0u);
			Check(SavedDebugPipe, "Read debug logging state");
			if (SavedDebugPipe > 1)
			{
				throw new IOException("Unexpected debug logging state: " + SavedDebugPipe);
			}
			Directory.CreateDirectory(Path.GetDirectoryName(RecoveryPath));
			File.WriteAllText(RecoveryPath, SavedDebugPipe.ToString());
			Check(fl_set_debug_pipe(0u, 0), "Pause IR debug logging");
			if (fl_get_debug_pipe(0u) != 0)
			{
				throw new IOException("IR debug logging did not turn off.");
			}
			Check(fl_usb_iface_en(0, 1), "Enable raw capture");
		}
		finally
		{
			fl_close_device();
		}
		num = fl_open_device_alt(8352u, "flirc.tv");
		if (num != 2)
		{
			throw new IOException("Could not open raw capture interface (" + num + ").");
		}
	}

	public static void Restore()
	{
		if (SavedDebugPipe < 0 && File.Exists(RecoveryPath))
		{
			bool flag = !int.TryParse(File.ReadAllText(RecoveryPath), out var result);
			if (!flag)
			{
				bool flag2 = ((result < 0 || result > 1) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new IOException("Receiver recovery record is invalid.");
			}
			SavedDebugPipe = result;
		}
		fl_close_device();
		int num = fl_open_device(8352u, "flirc.tv");
		try
		{
			if (num != 2)
			{
				throw new IOException("Reconnect FLIRC, then run Restore FLIRC keyboard mode. Code: " + num);
			}
			Check(fl_usb_iface_en(0, 0), "Restore keyboard mode");
			int savedDebugPipe = SavedDebugPipe;
			if ((uint)savedDebugPipe <= 1u)
			{
				Check(fl_set_debug_pipe(0u, (byte)SavedDebugPipe), "Restore debug logging state");
				if (fl_get_debug_pipe(0u) != SavedDebugPipe)
				{
					throw new IOException("Debug logging state was not restored.");
				}
				SavedDebugPipe = -1;
			}
			if (File.Exists(RecoveryPath))
			{
				File.Delete(RecoveryPath);
			}
		}
		finally
		{
			fl_close_device();
		}
	}
}
internal sealed record Frame(string Code, int Offset);
internal static class Decoder
{
	public static List<Frame> Read(ushort[] pulses)
	{
		List<Frame> list = new List<Frame>();
		for (int i = 0; i + 50 < pulses.Length; i++)
		{
			ushort num = pulses[i];
			bool flag = ((num < 3200 || num > 4800) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				ushort num2 = pulses[i + 1];
				bool flag3 = ((num2 < 3200 || num2 > 4800) ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				continue;
			}
			uint num3 = 0u;
			bool flag4 = true;
			for (int j = 0; j < 24; j++)
			{
				int num4 = pulses[i + 2 + 2 * j];
				int num5 = num4 + pulses[i + 3 + 2 * j];
				if ((num4 < 300 || num4 > 750) ? true : false)
				{
					flag4 = false;
					break;
				}
				int num6 = ((num5 < 1200 || num5 > 1800) ? ((num5 >= 2200 && num5 <= 2800) ? 1 : (-1)) : 0);
				if (num6 < 0)
				{
					flag4 = false;
					break;
				}
				num3 = (num3 << 1) | (uint)num6;
			}
			if (flag4)
			{
				num = pulses[i + 50];
				if (num >= 300 && num <= 750 && ((num3 >> 12) ^ (num3 & 0xFFF)) == 4095)
				{
					list.Add(new Frame("RCA:" + num3.ToString("X6"), i));
					i += 50;
				}
			}
		}
		return list;
	}
}
internal sealed record StartupOptions(bool StartWithWindows = false);
internal sealed class StartupSettings(string? folder = null)
{
	private readonly string root = folder ?? AppPaths.RemoteRoot;

	private string PathName => Path.Combine(root, "startup.json");

	public StartupOptions Load()
	{
		if (!File.Exists(PathName))
		{
			return new StartupOptions();
		}
		try
		{
			return JsonSerializer.Deserialize<StartupOptions>(File.ReadAllText(PathName)) ?? throw new IOException("Empty startup settings.");
		}
		catch when (File.Exists(PathName + ".bak"))
		{
			return JsonSerializer.Deserialize<StartupOptions>(File.ReadAllText(PathName + ".bak")) ?? throw new IOException("Empty startup backup.");
		}
	}

	public void Save(StartupOptions options)
	{
		Directory.CreateDirectory(root);
		File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(options));
		if (File.Exists(PathName))
		{
			File.Replace(PathName + ".tmp", PathName, PathName + ".bak");
		}
		else
		{
			File.Move(PathName + ".tmp", PathName);
		}
	}
}
internal static class StartupRegistration
{
	internal const string Entry = "Y2Ksettings";

	private const string Run = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";

	private const string Approval = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run";

	public static string Command(string executable)
	{
		return "\"" + Path.GetFullPath(executable) + "\" --startup";
	}

	public static bool DisabledByWindows()
	{
		using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run");
		byte[] array = registryKey?.GetValue("Y2Ksettings") as byte[];
		bool flag = array != null && array.Length != 0;
		if (flag)
		{
			byte b = array[0];
			bool flag2 = ((b == 3 || b == 7) ? true : false);
			flag = flag2;
		}
		return flag;
	}

	public static void Apply(bool enabled, string executable, bool explicitChoice = false)
	{
		using RegistryKey registryKey = Registry.CurrentUser.CreateSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
		if (enabled)
		{
			registryKey.SetValue("Y2Ksettings", Command(executable));
		}
		else
		{
			if(string.Equals(registryKey.GetValue("Y2Ksettings") as string, Command(executable), StringComparison.OrdinalIgnoreCase))
				registryKey.DeleteValue("Y2Ksettings", throwOnMissingValue: false);
		}
		if (enabled & explicitChoice)
		{
			using RegistryKey registryKey2 = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run", writable: true);
			registryKey2?.DeleteValue("Y2Ksettings", throwOnMissingValue: false);
		}
		// The original Remote startup shortcut belongs to the original app.
	}

	private static void RemoveLegacyShortcut(string executable)
	{
		string text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Y2Kable Remote.lnk");
		if (!File.Exists(text))
		{
			return;
		}
		Type typeFromProgID = Type.GetTypeFromProgID("WScript.Shell");
		if ((object)typeFromProgID == null)
		{
			return;
		}
		dynamic val = null;
		dynamic val2 = null;
		try
		{
			val = Activator.CreateInstance(typeFromProgID);
			val2 = val.CreateShortcut(text);
			if (string.Equals(Path.GetFullPath(val2.TargetPath), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase))
			{
				string text2 = Path.Combine(AppPaths.RemoteRoot, "legacy-startup-shortcut.bak");
				Directory.CreateDirectory(Path.GetDirectoryName(text2));
				File.Copy(text, text2, overwrite: true);
				File.Delete(text);
			}
		}
		finally
		{
			if ((object)val2 != null)
			{
				Marshal.FinalReleaseComObject(val2);
			}
			if ((object)val != null)
			{
				Marshal.FinalReleaseComObject(val);
			}
		}
	}
}
