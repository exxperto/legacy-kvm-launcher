using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml;

// System.Threading.Timer и System.Windows.Forms.Timer конфликтуют по имени
using WinTimer = System.Windows.Forms.Timer;

namespace IKvmLauncher
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            // --prepare <jnlp> [java.exe]: скачать клиентские файлы с BMC и выйти
            if (args.Length >= 2 && args[0] == "--prepare")
            {
                string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
                string dataDir = Path.Combine(exeDir, "data");
                string javaExe = args.Length >= 3 ? args[2] : ClientFiles.FindJava(exeDir);
                var langs = Language.LoadAll(Path.Combine(exeDir, "lang"));
                var uiLang = langs.Count > 0 ? langs[0] : new Language();
                try
                {
                    ClientFiles.Ensure(args[1], dataDir, javaExe, uiLang,
                                       delegate(string m) { Console.WriteLine(m); },
                                       delegate { Console.WriteLine("preparing client files..."); });
                    Console.WriteLine("OK: " + dataDir);
                }
                catch (Exception e)
                {
                    Console.WriteLine("FAIL: " + e.Message);
                    Environment.ExitCode = 1;
                }
                return;
            }

            // --bmc-test <host> <user> <password>: проверить вход и получение JNLP без GUI
            if (args.Length >= 4 && args[0] == "--bmc-test")
            {
                try
                {
                    var client = new MainForm.BmcClient(args[1]);
                    client.Login(args[2], args[3]);
                    string xml = client.GetJnlp();
                    string path = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "bmc-test.jnlp");
                    File.WriteAllText(path, xml);
                    Console.WriteLine("OK: jnlp " + xml.Length + " chars -> " + path);
                }
                catch (Exception e)
                {
                    Console.WriteLine("FAIL: " + e.Message);
                    Environment.ExitCode = 1;
                }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string shot = null;
            string lang = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--shot" && i + 1 < args.Length) shot = args[++i];
                else if (args[i] == "--lang" && i + 1 < args.Length) lang = args[++i];
            }

            var form = new MainForm(lang);
            form.SuppressSave = shot != null;   // --shot не должен трогать чужой конфиг
            if (shot != null)
            {
                form.Shown += delegate
                {
                    var t = new WinTimer { Interval = 1200 };
                    t.Tick += delegate
                    {
                        t.Stop();
                        try
                        {
                            using (var bmp = new Bitmap(form.Width, form.Height))
                            {
                                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                                bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                        catch (Exception e)
                        {
                            File.WriteAllText(shot + ".err.txt", e.ToString());
                        }
                        form.Close();
                    };
                    t.Start();
                };
            }

            Application.Run(form);
        }
    }

    /// <summary>Один язык интерфейса: набор пар ключ=значение из lang\*.txt.</summary>
    public class Language
    {
        public string Code = "en";
        public string Name = "English";
        public readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public override string ToString() { return Name; }

        public string T(string key, params object[] fmt)
        {
            string value;
            if (!Map.TryGetValue(key, out value)) value = key;
            // в файлах языков переводы строк пишутся как \n
            string text = (value ?? "").Replace("\\n", Environment.NewLine);
            if (fmt != null && fmt.Length > 0)
            {
                try { return string.Format(text, fmt); }
                catch { return text; }
            }
            return text;
        }

        public static List<Language> LoadAll(string dir)
        {
            var result = new List<Language>();
            try
            {
                if (!Directory.Exists(dir)) return result;
                foreach (var file in Directory.GetFiles(dir, "*.txt"))
                {
                    var lang = new Language();
                    foreach (var raw in File.ReadAllLines(file, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (k.Equals("code", StringComparison.OrdinalIgnoreCase)) lang.Code = v;
                        else if (k.Equals("name", StringComparison.OrdinalIgnoreCase)) lang.Name = v;
                        else lang.Map[k] = v;
                    }
                    if (lang.Map.Count > 0) result.Add(lang);
                }
            }
            catch { }
            return result;
        }
    }

    public class MainForm : Form
    {
        private readonly string _bundle;
        private readonly string _data;
        private readonly string _sessions;

        private readonly List<Language> _languages = new List<Language>();
        private Language _lang;

        // блок BMC
        private GroupBox _grpBmc;
        private Label _lblIp, _lblUser, _lblPass, _lblFetchState;
        private TextBox _txtIp, _txtUser, _txtPass;
        private CheckBox _chkRemember;
        private Button _btnFetch;

        // блок локального JNLP
        private GroupBox _grpLocal;
        private Label _lblJnlp, _lblJava, _lblToken, _lblBmc;
        private TextBox _jnlpBox, _javaBox;
        private Button _btnBrowse, _btnFind, _btnJavaBrowse;

        // низ
        private Button _launchBtn, _stopBtn, _bmcBtn, _btnLogs, _btnReset;
        private Label _lblLang, _status;
        private ComboBox _cmbLang;
        private TextBox _log;
        private ToolTip _tips;

        private WinTimer _poll;
        private Process _stage1;
        private Process _kvmWindow;
        private DateTime _startedAt;
        private bool _waiting;
        private string _bmcHost = "";
        private bool _javaManual;
        private bool _loading = true;

        /// <summary>Не сохранять настройки (режим --shot).</summary>
        public bool SuppressSave { get; set; }

        private string _statusKey = "status.ready";
        private object[] _statusArgs = new object[0];

        public MainForm(string forcedLang)
        {
            _bundle = Path.GetDirectoryName(Application.ExecutablePath);
            _data = Path.Combine(_bundle, "data");
            _sessions = Path.Combine(_bundle, "sessions");
            Directory.CreateDirectory(_sessions);

            _languages.AddRange(Language.LoadAll(Path.Combine(_bundle, "lang")));
            if (_languages.Count == 0)
            {
                var fallback = new Language();
                fallback.Map["title"] = "iKVM Launcher";
                _languages.Add(fallback);
            }

            _lang = _languages[0];
            if (forcedLang != null) { var f = _languages.Find(x => x.Code.Equals(forcedLang, StringComparison.OrdinalIgnoreCase)); if (f != null) _lang = f; }

            BuildLayout();
            LoadSettings();
            if (forcedLang != null) { var f = _languages.Find(x => x.Code.Equals(forcedLang, StringComparison.OrdinalIgnoreCase)); if (f != null) _lang = f; }
            _cmbLang.SelectedItem = _lang;
            ApplyLanguage();
            FillJavaDefault();
            UpdateHints();

            Log("bundle: " + _bundle);

            _poll = new WinTimer { Interval = 500 };
            _poll.Tick += delegate { PollState(); };

            _loading = false;
        }

        // --------------------------------------------------------------- разметка

        private void BuildLayout()
        {
            ClientSize = new Size(820, 700);
            MinimumSize = new Size(760, 620);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            AllowDrop = true;

            _tips = new ToolTip { AutoPopDelay = 12000, InitialDelay = 400, ReshowDelay = 100 };

            // --- блок 1: получить JNLP с BMC ---
            _grpBmc = new GroupBox { Location = new Point(10, 10), Size = new Size(800, 120), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _lblIp = new Label { Location = new Point(14, 24), AutoSize = true };
            _txtIp = new TextBox { Location = new Point(14, 44), Width = 150 };
            _lblUser = new Label { Location = new Point(176, 24), AutoSize = true };
            _txtUser = new TextBox { Location = new Point(176, 44), Width = 150 };
            _lblPass = new Label { Location = new Point(338, 24), AutoSize = true };
            _txtPass = new TextBox { Location = new Point(338, 44), Width = 150, UseSystemPasswordChar = true };
            _chkRemember = new CheckBox { Location = new Point(500, 46), Width = 280, AutoSize = true };
            _btnFetch = new Button { Location = new Point(500, 72), Width = 290, Height = 28 };
            _lblFetchState = new Label { Location = new Point(14, 80), Width = 470, Height = 30, ForeColor = Color.DimGray, AutoEllipsis = true };
            _grpBmc.Controls.AddRange(new Control[] { _lblIp, _txtIp, _lblUser, _txtUser, _lblPass, _txtPass, _chkRemember, _btnFetch, _lblFetchState });

            // --- блок 2: локальный JNLP и Java ---
            _grpLocal = new GroupBox { Location = new Point(10, 138), Size = new Size(800, 134), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _lblJnlp = new Label { Location = new Point(14, 30), AutoSize = true };
            _jnlpBox = new TextBox { Location = new Point(90, 27), Width = 520 };
            _btnBrowse = new Button { Location = new Point(616, 26), Width = 80, Height = 24 };
            _btnFind = new Button { Location = new Point(700, 26), Width = 96, Height = 24 };
            _lblJava = new Label { Location = new Point(14, 64), AutoSize = true };
            _javaBox = new TextBox { Location = new Point(90, 61), Width = 520 };
            _btnJavaBrowse = new Button { Location = new Point(616, 60), Width = 80, Height = 24 };
            _lblToken = new Label { Location = new Point(90, 90), Width = 700, Height = 18, ForeColor = Color.DimGray, AutoEllipsis = true };
            _lblBmc = new Label { Location = new Point(90, 108), Width = 700, Height = 18, ForeColor = Color.DimGray, AutoEllipsis = true };
            _grpLocal.Controls.AddRange(new Control[] { _lblJnlp, _jnlpBox, _btnBrowse, _btnFind, _lblJava, _javaBox, _btnJavaBrowse, _lblToken, _lblBmc });

            // --- строки кнопок ---
            _launchBtn = new Button { Location = new Point(10, 282), Width = 180, Height = 34 };
            _stopBtn = new Button { Location = new Point(196, 282), Width = 130, Height = 34, Enabled = false };
            _bmcBtn = new Button { Location = new Point(332, 282), Width = 170, Height = 34 };
            _btnLogs = new Button { Location = new Point(508, 282), Width = 90, Height = 34 };
            _btnReset = new Button { Location = new Point(10, 322), Width = 200, Height = 30, ForeColor = Color.FromArgb(160, 30, 30) };
            _lblLang = new Label { Location = new Point(604, 290), AutoSize = true };
            _cmbLang = new ComboBox { Location = new Point(672, 286), Width = 138, DropDownStyle = ComboBoxStyle.DropDownList };

            _status = new Label { Location = new Point(10, 362), Width = 800, Height = 20, AutoEllipsis = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };

            _log = new TextBox
            {
                Location = new Point(10, 386),
                Width = 800,
                Height = 304,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 8.5f),
                BackColor = Color.FromArgb(250, 250, 250),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };

            foreach (var l in _languages) _cmbLang.Items.Add(l);
            _cmbLang.DisplayMember = "Name";

            Controls.AddRange(new Control[]
            {
                _grpBmc, _grpLocal,
                _launchBtn, _stopBtn, _bmcBtn, _btnLogs, _btnReset, _lblLang, _cmbLang,
                _status, _log
            });

            _cmbLang.SelectedIndexChanged += delegate { var sel = _cmbLang.SelectedItem as Language; if (sel != null) { _lang = sel; ApplyLanguage(); UpdateHints(); SaveSettings(); } };
            _btnFetch.Click += delegate { FetchJnlpFromBmc(); };
            _btnFind.Click += delegate { AutoFindJnlp(true); UpdateHints(); };
            _btnBrowse.Click += delegate { BrowseJnlp(); };
            _btnJavaBrowse.Click += delegate { BrowseJava(); };
            _launchBtn.Click += delegate { Launch(); };
            _stopBtn.Click += delegate { StopAll(true); };
            _bmcBtn.Click += delegate { OpenBmc(); };
            _btnLogs.Click += delegate { OpenFolder(Path.Combine(_sessions, "logs")); };
            _btnReset.Click += delegate { ConfirmReset(); };

            _chkRemember.CheckedChanged += delegate { SaveSettings(); };

            FormClosing += delegate { SaveSettings(); StopAll(false); };
            DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0 && files[0].EndsWith(".jnlp", StringComparison.OrdinalIgnoreCase))
                {
                    _jnlpBox.Text = files[0];
                    UpdateHints();
                    Log("jnlp from drag&drop: " + files[0]);
                }
            };
        }

        /// <summary>Проставляет все подписи из текущего языка.</summary>
        private void ApplyLanguage()
        {
            Text = _lang.T("title");
            _grpBmc.Text = _lang.T("grp.bmc");
            _grpLocal.Text = _lang.T("grp.local");

            _lblIp.Text = _lang.T("lbl.ip");
            _lblUser.Text = _lang.T("lbl.user");
            _lblPass.Text = _lang.T("lbl.pass");
            _lblJnlp.Text = _lang.T("lbl.jnlp");
            _lblJava.Text = _lang.T("lbl.java");
            _lblLang.Text = _lang.T("lbl.lang");

            _btnFetch.Text = _lang.T("btn.fetch");
            _btnBrowse.Text = _lang.T("btn.browse");
            _btnFind.Text = _lang.T("btn.find");
            _btnJavaBrowse.Text = _lang.T("btn.browse");
            _launchBtn.Text = _lang.T("btn.launch");
            _stopBtn.Text = _lang.T("btn.stop");
            _bmcBtn.Text = _lang.T("btn.bmc");
            _btnLogs.Text = _lang.T("btn.logs");
            _btnReset.Text = _lang.T("btn.reset");
            _chkRemember.Text = _lang.T("chk.remember");

            _tips.SetToolTip(_btnFind, _lang.T("tip.find"));
            _tips.SetToolTip(_btnFetch, _lang.T("tip.fetch"));
            _tips.SetToolTip(_launchBtn, _lang.T("tip.launch"));
            _tips.SetToolTip(_stopBtn, _lang.T("tip.stop"));
            _tips.SetToolTip(_bmcBtn, _lang.T("tip.bmc"));
            _tips.SetToolTip(_btnLogs, _lang.T("tip.logs"));
            _tips.SetToolTip(_btnReset, _lang.T("tip.reset"));
            _tips.SetToolTip(_btnJavaBrowse, _lang.T("tip.javabrowse"));
            _tips.SetToolTip(_chkRemember, _lang.T("tip.remember"));
            _tips.SetToolTip(_txtPass, _lang.T("tip.pass"));

            RenderStatus();
        }

        private void SetStatus(string key, params object[] args)
        {
            _statusKey = key;
            _statusArgs = args ?? new object[0];
            RenderStatus();
        }

        private void RenderStatus()
        {
            if (_status == null || _lang == null) return;
            _status.Text = _lang.T(_statusKey, _statusArgs);
        }

        // ------------------------------------------------------------- служебное

        private void Log(string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
            try
            {
                if (_log != null) _log.AppendText(line + Environment.NewLine);
                Directory.CreateDirectory(Path.Combine(_sessions, "logs"));
                File.AppendAllText(Path.Combine(_sessions, "logs", "launcher.log"), line + Environment.NewLine);
            }
            catch { }
        }

        private static void OpenFolder(string path)
        {
            try { Directory.CreateDirectory(path); Process.Start("explorer.exe", "\"" + path + "\""); } catch { }
        }

        private string IniPath { get { return Path.Combine(_sessions, "launcher.ini"); } }
        private string CredPath { get { return Path.Combine(_sessions, "credentials.dat"); } }

        private void LoadSettings()
        {
            try
            {
                if (File.Exists(IniPath))
                {
                    foreach (var raw in File.ReadAllLines(IniPath))
                    {
                        int i = raw.IndexOf('=');
                        if (i <= 0) continue;
                        string k = raw.Substring(0, i).Trim();
                        string v = raw.Substring(i + 1).Trim();
                        if (k == "jnlp" && File.Exists(v)) _jnlpBox.Text = v;
                        if (k == "java" && File.Exists(v)) _javaBox.Text = v;
                        if (k == "ip") _txtIp.Text = v;
                        if (k == "user") _txtUser.Text = v;
                        if (k == "lang")
                        {
                            var f = _languages.Find(x => x.Code.Equals(v, StringComparison.OrdinalIgnoreCase));
                            if (f != null) _lang = f;
                        }
                        if (k == "remember") _chkRemember.Checked = v == "1";
                        if (k == "java_manual") _javaManual = v == "1";
                    }
                }

                // Java 8 в комплекте — путь по умолчанию, если пользователь не выбрал свою вручную
                string bundled = Path.Combine(_bundle, @"jre8\bin\java.exe");
                if (!_javaManual && File.Exists(bundled)) _javaBox.Text = bundled;

                if (_chkRemember.Checked && File.Exists(CredPath))
                {
                    try
                    {
                        byte[] enc = File.ReadAllBytes(CredPath);
                        string plain = Encoding.UTF8.GetString(ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser));
                        int nl = plain.IndexOf('\n');
                        if (nl > 0)
                        {
                            if (plain.Substring(0, nl).Length > 0) _txtUser.Text = plain.Substring(0, nl);
                            _txtPass.Text = plain.Substring(nl + 1);
                        }
                    }
                    catch (Exception e) { Log("credentials: " + e.Message); }
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            // во время конструирования и загрузки настроек писать их обратно нельзя:
            // CheckedChanged/SelectedIndexChanged успевают сработать на заполнении полей
            if (_loading || SuppressSave) return;
            try
            {
                File.WriteAllLines(IniPath, new[]
                {
                    "jnlp=" + _jnlpBox.Text,
                    "java=" + _javaBox.Text,
                    "ip=" + _txtIp.Text,
                    "user=" + _txtUser.Text,
                    "lang=" + (_lang != null ? _lang.Code : "en"),
                    "remember=" + (_chkRemember.Checked ? "1" : "0"),
                    "java_manual=" + (_javaManual && !IsBundledJava(_javaBox.Text) ? "1" : "0")
                });

                if (_chkRemember.Checked && (_txtUser.Text.Length > 0 || _txtPass.Text.Length > 0))
                {
                    byte[] enc = ProtectedData.Protect(
                        Encoding.UTF8.GetBytes(_txtUser.Text + "\n" + _txtPass.Text),
                        null, DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(CredPath, enc);
                }
                else if (File.Exists(CredPath))
                {
                    File.Delete(CredPath);
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ определение

        private string DetectJava()
        {
            return ClientFiles.FindJava(_bundle);
        }

        private void FillJavaDefault()
        {
            if (!string.IsNullOrEmpty(_javaBox.Text) && File.Exists(_javaBox.Text)) return;
            string detected = DetectJava();
            if (detected.Length > 0) _javaBox.Text = detected;
        }

        private void AutoFindJnlp(bool force)
        {
            if (!force && !string.IsNullOrEmpty(_jnlpBox.Text) && File.Exists(_jnlpBox.Text)) return;

            string best = "";
            DateTime bestTime = DateTime.MinValue;
            var dirs = new List<string> { _bundle, _sessions };
            try { dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")); } catch { }
            try { dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)); } catch { }

            foreach (var dir in dirs)
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in Directory.GetFiles(dir, "*.jnlp"))
                    {
                        var t = File.GetLastWriteTime(f);
                        if (t > bestTime) { bestTime = t; best = f; }
                    }
                }
                catch { }
            }
            if (best.Length > 0)
            {
                _jnlpBox.Text = best;
                Log("jnlp found: " + best);
            }
        }

        private void UpdateHints()
        {
            if (_lblToken == null) return;

            if (string.IsNullOrEmpty(_jnlpBox.Text) || !File.Exists(_jnlpBox.Text))
            {
                _lblToken.Text = _lang.T("hint.nojnlp");
                _lblToken.ForeColor = Color.Firebrick;
                _lblBmc.Text = "";
                _bmcBtn.Enabled = false;
                return;
            }

            var age = DateTime.Now - File.GetLastWriteTime(_jnlpBox.Text);
            _lblToken.Text = _lang.T("hint.token", File.GetLastWriteTime(_jnlpBox.Text).ToString("HH:mm"), (int)age.TotalMinutes);
            _lblToken.ForeColor = age.TotalMinutes > 5 ? Color.Firebrick : Color.SeaGreen;

            _bmcHost = ReadBmcHost(_jnlpBox.Text);
            _lblBmc.Text = _bmcHost.Length > 0 ? _lang.T("hint.bmc", _bmcHost) : "";
            if (_bmcHost.Length > 0 && _txtIp.Text.Length == 0) _txtIp.Text = _bmcHost;
            _bmcBtn.Enabled = _bmcHost.Length > 0;
        }

        private static string ReadBmcHost(string jnlp)
        {
            try
            {
                var doc = new XmlDocument();
                doc.Load(jnlp);
                var cb = doc.SelectSingleNode("/jnlp/@codebase");
                if (cb != null) return new Uri(cb.Value).Host;
                foreach (XmlNode n in doc.SelectNodes("//application-desc/argument"))
                    if (n.InnerText.StartsWith("http")) return new Uri(n.InnerText).Host;
            }
            catch { }
            return "";
        }

        // ------------------------------------------------------------ JNLP с BMC

        // ------------------------------------------------------------ сброс iKVM

        /// <summary>
        /// Сбрасывает все iKVM-сессии на BMC — тот же запрос, что кнопка
        /// Remote Control → IKVM Reset в веб-интерфейсе (POST /cgi/op.cgi, op=main_resetkvm).
        /// </summary>
        private void ConfirmReset()
        {
            string host = _txtIp.Text.Trim().Replace("https://", "").Replace("http://", "").TrimEnd('/');
            if (host.Length == 0)
            {
                MessageBox.Show(this, _lang.T("msg.nohost.text"), _lang.T("msg.nohost.title"),
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(this, _lang.T("msg.reset.text"), _lang.T("msg.reset.title"),
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            string user = _txtUser.Text.Trim();
            string pass = _txtPass.Text;

            _btnReset.Enabled = false;
            SetStatus("status.resetting");
            Log("ikvm reset requested for " + host);

            var thread = new Thread(delegate()
            {
                string error = null;
                string result = null;
                try
                {
                    var client = new BmcClient(host);
                    client.Login(user, pass);
                    result = client.ResetIkvm();
                }
                catch (Exception e) { error = e.Message; }

                try
                {
                    Invoke((MethodInvoker)delegate
                    {
                        _btnReset.Enabled = true;
                        if (error == null)
                        {
                            SetStatus("status.resetdone");
                            Log("ikvm reset ok: " + result);
                        }
                        else
                        {
                            SetStatus("status.resetfailed");
                            Log("ikvm reset error: " + error);
                            MessageBox.Show(this, _lang.T("msg.login.text", error), _lang.T("msg.reset.title"),
                                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    });
                }
                catch { }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private void FetchJnlpFromBmc()
        {
            string host = _txtIp.Text.Trim();
            if (host.Length == 0)
            {
                MessageBox.Show(this, _lang.T("msg.nohost.text"), _lang.T("msg.nohost.title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            host = host.Replace("https://", "").Replace("http://", "").TrimEnd('/');
            string user = _txtUser.Text.Trim();
            string pass = _txtPass.Text;

            _btnFetch.Enabled = false;
            _lblFetchState.ForeColor = Color.DimGray;
            _lblFetchState.Text = _lang.T("fetch.connecting", host);
            SetStatus("status.fetching");
            Log("bmc login: " + host + " as " + user);

            var thread = new Thread(delegate()
            {
                string error = null;
                string xml = null;
                try
                {
                    var client = new BmcClient(host);
                    client.Login(user, pass);
                    xml = client.GetJnlp();
                }
                catch (Exception e) { error = e.Message; }

                try
                {
                    Invoke((MethodInvoker)delegate
                    {
                        _btnFetch.Enabled = true;
                        if (xml != null)
                        {
                            string path = Path.Combine(_sessions, "launch.jnlp");
                            File.WriteAllText(path, xml, new UTF8Encoding(false));
                            _jnlpBox.Text = path;
                            _lblFetchState.ForeColor = Color.SeaGreen;
                            _lblFetchState.Text = _lang.T("fetch.ok");
                            UpdateHints();
                            SetStatus("status.fetched");
                            Log("jnlp saved: " + path + " (" + xml.Length + " chars)");
                        }
                        else
                        {
                            _lblFetchState.ForeColor = Color.Firebrick;
                            _lblFetchState.Text = _lang.T("fetch.failed", error);
                            SetStatus("status.fetchfailed");
                            Log("bmc login/jnlp error: " + error);
                            MessageBox.Show(this, _lang.T("msg.login.text", error), _lang.T("msg.login.title"),
                                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    });
                }
                catch { }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        /// <summary>Клиент BMC: Redfish-сессия + получение JNLP.</summary>
        internal sealed class BmcClient
        {
            private readonly CookieContainer _jar = new CookieContainer();
            private readonly string _base;
            private string _token;
            private string _csrf;
            private readonly StringBuilder _diag = new StringBuilder();

            public BmcClient(string host) { _base = "https://" + host; }

            public void Login(string user, string pass)
            {
                ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768;

                // страница входа выставляет cookie SSO=1; без неё часть CGI не отвечает
                TryGet("/");

                string body = "{\"UserName\":" + Json(user) + ",\"Password\":" + Json(pass) + "}";
                var req = Build("/redfish/v1/SessionService/Sessions");
                req.Method = "POST";
                req.ContentType = "application/json";
                byte[] payload = Encoding.UTF8.GetBytes(body);
                req.ContentLength = payload.Length;
                using (var s = req.GetRequestStream()) s.Write(payload, 0, payload.Length);

                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        _token = resp.Headers["X-Auth-Token"];
                    }
                }
                catch (WebException we)
                {
                    var resp = we.Response as HttpWebResponse;
                    int code = resp != null ? (int)resp.StatusCode : 0;
                    if (code == 401 || code == 403) throw new Exception("auth failed (HTTP " + code + ")");
                    throw new Exception("login error: " + we.Message + (code > 0 ? " (HTTP " + code + ")" : ""));
                }

                if (string.IsNullOrEmpty(_token)) throw new Exception("no X-Auth-Token in response");
                _diag.Append("redfish: token ok, cookies=").Append(_jar.Count).Append("; ");

                // часть прошивок отдаёт JNLP только по cookie-сессии от login.cgi
                CookieLogin(user, pass);
            }

            /// <summary>Классический вход через форму: даёт cookie-сессию для CGI.</summary>
            private void CookieLogin(string user, string pass)
            {
                try
                {
                    // в JS веб-интерфейса логин уходит base64-строкой с ведущим "?"
                    string form = "?name=" + Uri.EscapeDataString(Base64(user)) +
                                  "&pwd=" + Uri.EscapeDataString(Base64(pass)) + "&check=00";
                    var req = Build("/cgi/login.cgi");
                    req.Method = "POST";
                    req.AllowAutoRedirect = true;
                    req.ContentType = "application/x-www-form-urlencoded";
                    byte[] payload = Encoding.UTF8.GetBytes(form);
                    req.ContentLength = payload.Length;
                    using (var s = req.GetRequestStream()) s.Write(payload, 0, payload.Length);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        _diag.Append("login.cgi: ").Append((int)resp.StatusCode)
                             .Append(", cookies=").Append(_jar.Count).Append("; ");
                    }
                }
                catch (Exception e)
                {
                    _diag.Append("login.cgi: ").Append(e.Message).Append("; ");
                }
            }

            public string GetJnlp()
            {
                foreach (var path in new[]
                {
                    // так его открывает сам веб-интерфейс (commonUtil.js, getJNLPRequest)
                    "/cgi/url_redirect.cgi?url_name=ikvm&url_type=jwsk",
                    "/cgi/url_redirect.cgi?url_name=ikvm",
                    "/cgi/url_redirect.cgi?url_name=sol&url_type=jwss",
                    // запасные варианты для других прошивок
                    "/cgi/url_redirect.cgi?url_name=jnlp_ikvm",
                    "/cgi/url_redirect.cgi?url_name=jnlp",
                    "/launch.jnlp",
                    "/kvm.jnlp"
                })
                {
                    int code; string type;
                    string text = Fetch(path, out code, out type);
                    _diag.Append(Short(path)).Append(": ").Append(code)
                         .Append(' ').Append(type).Append(' ')
                         .Append(text == null ? 0 : text.Length).Append("b; ");
                    if (text != null && text.IndexOf("<jnlp", StringComparison.OrdinalIgnoreCase) >= 0) return text;
                }
                throw new Exception("BMC did not return a JNLP for this session — " + Diagnostics);
            }

            private static string Short(string path)
            {
                int i = path.IndexOf("url_name=", StringComparison.Ordinal);
                return i >= 0 ? path.Substring(i + 9) : path;
            }

            private string Fetch(string path, out int code, out string type)
            {
                code = 0;
                type = "";
                try
                {
                    var req = Build(path);
                    req.AllowAutoRedirect = true;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        code = (int)resp.StatusCode;
                        type = resp.ContentType ?? "";
                        return reader.ReadToEnd();
                    }
                }
                catch (WebException we)
                {
                    var resp = we.Response as HttpWebResponse;
                    if (resp != null) code = (int)resp.StatusCode;
                    return null;
                }
                catch { return null; }
            }

            private string TryGet(string path)
            {
                int code; string type;
                return Fetch(path, out code, out type);
            }

            private HttpWebRequest Build(string path)
            {
                var req = (HttpWebRequest)WebRequest.Create(_base + path);
                req.CookieContainer = _jar;
                req.AllowAutoRedirect = false;
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                req.Timeout = 20000;
                req.ReadWriteTimeout = 20000;
                if (!string.IsNullOrEmpty(_token)) req.Headers["X-Auth-Token"] = _token;
                if (!string.IsNullOrEmpty(_csrf)) req.Headers["CSRF_TOKEN"] = _csrf;
                return req;
            }

            public string Diagnostics { get { return _diag.ToString().Trim(); } }

            /// <summary>Похоже на кнопку Reset в веб-интерфейсе: POST /cgi/op.cgi, op=main_resetkvm.</summary>
            public string ResetIkvm()
            {
                EnsureCsrf();
                if (string.IsNullOrEmpty(_csrf))
                    throw new Exception("BMC did not expose a CSRF token — cannot reset iKVM");

                const string form = "op=main_resetkvm";
                var req = Build("/cgi/op.cgi");
                req.Method = "POST";
                req.ContentType = "application/x-www-form-urlencoded";
                req.AllowAutoRedirect = true;
                byte[] payload = Encoding.UTF8.GetBytes(form);
                req.ContentLength = payload.Length;
                using (var s = req.GetRequestStream()) s.Write(payload, 0, payload.Length);

                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        return (int)resp.StatusCode + " " + reader.ReadToEnd().Trim();
                }
                catch (WebException we)
                {
                    var resp = we.Response as HttpWebResponse;
                    if (resp != null)
                    {
                        using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                            throw new Exception("HTTP " + (int)resp.StatusCode + ": " + reader.ReadToEnd().Trim());
                    }
                    throw;
                }
            }

            /// <summary>
            /// BMC требует заголовок CSRF_TOKEN на POST-запросы к CGI. Значение лежит
            /// в HTML страницы: SmcCsrfInsert ("CSRF_TOKEN", "…").
            /// </summary>
            private void EnsureCsrf()
            {
                if (!string.IsNullOrEmpty(_csrf)) return;
                string html = TryGet("/cgi/url_redirect.cgi?url_name=topmenu");
                if (html == null) return;
                var m = System.Text.RegularExpressions.Regex.Match(
                    html, "SmcCsrfInsert\\s*\\(\\s*[\"']CSRF_TOKEN[\"']\\s*,\\s*[\"']([^\"']+)[\"']\\s*\\)");
                if (m.Success) _csrf = m.Groups[1].Value;
            }

            private static string Base64(string value)
            {
                return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? ""));
            }

            private static string Json(string value)
            {
                var sb = new StringBuilder("\"");
                foreach (char c in value ?? "")
                {
                    if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                    else if (c < ' ') sb.AppendFormat("\\u{0:x4}", (int)c);
                    else sb.Append(c);
                }
                return sb.Append('"').ToString();
            }
        }

        // --------------------------------------------------------------- кнопки

        private void BrowseJnlp()
        {
            using (var dlg = new OpenFileDialog { Filter = "JNLP (*.jnlp)|*.jnlp|All files (*.*)|*.*", Title = _lang.T("dlg.jnlp") })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK) { _jnlpBox.Text = dlg.FileName; UpdateHints(); }
            }
        }

        private bool IsBundledJava(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string bundled = Path.Combine(_bundle, @"jre8\bin\java.exe");
            return string.Equals(Path.GetFullPath(path), Path.GetFullPath(bundled), StringComparison.OrdinalIgnoreCase);
        }

        private void BrowseJava()
        {
            using (var dlg = new OpenFileDialog { Filter = "java.exe|java.exe|All files (*.*)|*.*", Title = _lang.T("dlg.java") })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _javaBox.Text = dlg.FileName;
                    _javaManual = !IsBundledJava(dlg.FileName);
                    SaveSettings();
                }
            }
        }

        private void OpenBmc()
        {
            if (_bmcHost.Length == 0) return;
            try { Process.Start("https://" + _bmcHost + "/"); }
            catch (Exception e) { Log("open browser: " + e.Message); }
        }

        // ---------------------------------------------------------------- запуск

        private void Launch()
        {
            try
            {
                if (string.IsNullOrEmpty(_jnlpBox.Text) || !File.Exists(_jnlpBox.Text))
                {
                    MessageBox.Show(this, _lang.T("msg.nojnlp.text"), _lang.T("msg.nojnlp.title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (string.IsNullOrEmpty(_javaBox.Text) || !File.Exists(_javaBox.Text))
                {
                    _javaBox.Text = DetectJava();
                    if (_javaBox.Text.Length == 0)
                    {
                        MessageBox.Show(this, _lang.T("msg.nojava.text"), _lang.T("msg.nojava.title"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                }

                var age = DateTime.Now - File.GetLastWriteTime(_jnlpBox.Text);
                if (age.TotalMinutes > 5)
                {
                    var answer = MessageBox.Show(this,
                        _lang.T("msg.stale.text", File.GetLastWriteTime(_jnlpBox.Text).ToString("HH:mm"), (int)age.TotalMinutes),
                        _lang.T("msg.stale.title"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (answer != DialogResult.Yes) return;
                }

                StopAll(false);
                StartStage1();
            }
            catch (Exception e)
            {
                SetStatus("status.failed");
                Log("EXCEPTION: " + e);
                MessageBox.Show(this, e.Message, _lang.T("msg.error.title"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void StartStage1()
        {
            EnsureData(_jnlpBox.Text);

            string mainJar = Newest(Path.Combine(_data, "iKVM__*.jar"));
            string natJar = Newest(Path.Combine(_data, "libwin_x86_64__*.jar"));
            if (mainJar.Length == 0 || natJar.Length == 0) throw new Exception("bundle incomplete: data\\iKVM__*.jar / libwin_x86_64__*.jar");

            string tools = Path.Combine(_data, "tools");
            string natives = Path.Combine(_data, "native");
            string shim = Path.Combine(_data, "shim");

            var doc = new XmlDocument();
            doc.Load(_jnlpBox.Text);
            var nodes = doc.SelectNodes("//application-desc/argument");
            if (nodes == null || nodes.Count == 0) throw new Exception("JNLP has no <argument> entries");

            var args = new List<string>();
            foreach (XmlNode n in nodes) args.Add(n.InnerText);

            string tmp = Path.Combine(_sessions, "tmp");
            string uhome = Path.Combine(_sessions, "uhome");
            Directory.CreateDirectory(tmp);
            Directory.CreateDirectory(uhome);
            foreach (var f in Directory.GetFileSystemEntries(tmp)) TryDelete(f);

            string argsFile = Path.Combine(_sessions, "args-kvm.txt");
            File.WriteAllText(argsFile, string.Join("\n\0\n", args.ToArray()), new UTF8Encoding(false));

            KillStrayProcesses();

            string cp = string.Join(";", new[] { tools, mainJar, natJar });
            string cmdline = string.Format(
                "-Duser.home=\"{0}\" -Djava.io.tmpdir=\"{1}\" -Djava.library.path=\"{2}\" -cp \"{3}\" LaunchKVM \"{4}\"",
                uhome, tmp, natives, cp, argsFile);

            var psi = new ProcessStartInfo(_javaBox.Text, cmdline)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _bundle,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["PATH"] = shim + ";" + (Environment.GetEnvironmentVariable("PATH") ?? "");

            Log("java: " + _javaBox.Text);
            Log("arguments from jnlp: " + args.Count);

            _stage1 = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _stage1.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) Log("[jvm] " + e.Data); };
            _stage1.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) Log("[jvm!] " + e.Data); };
            _stage1.Start();
            _stage1.BeginOutputReadLine();
            _stage1.BeginErrorReadLine();

            _startedAt = DateTime.Now;
            _waiting = true;
            _launchBtn.Enabled = false;
            _stopBtn.Enabled = true;
            SetStatus("status.launching");
            _poll.Start();
        }

        // ------------------------------------------------- подготовка JAR-файлов

        private void EnsureData(string jnlpPath)
        {
            ClientFiles.Ensure(jnlpPath, _data, _javaBox.Text, _lang, Log,
                               delegate { SetStatus("status.preparing"); });
        }

        private void PollState()
        {
            if (!_waiting) return;

            var window = FindKvmWindow();
            if (window != null)
            {
                _kvmWindow = window;
                _waiting = false;
                _poll.Stop();
                SetStatus("status.running", window.Id);
                Log("kvm window: '" + window.MainWindowTitle + "' pid=" + window.Id);
                _launchBtn.Enabled = true;
                return;
            }

            double elapsed = (DateTime.Now - _startedAt).TotalSeconds;
            bool dead = _stage1 == null || SafeHasExited(_stage1);

            if (dead && elapsed > 3)
            {
                _waiting = false;
                _poll.Stop();
                _launchBtn.Enabled = true;
                SetStatus("status.failed");
                Log("stage1 finished without window. possible reasons:");
                Log("  1) token in jnlp expired - fetch a fresh one;");
                Log("  2) stale kvm session on bmc - IKVM Reset;");
                Log("  3) console already open in another session.");
                return;
            }

            if (elapsed > 45)
            {
                _waiting = false;
                _poll.Stop();
                _launchBtn.Enabled = true;
                SetStatus("status.timeout");
            }
        }

        private static Process FindKvmWindow()
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.MainWindowTitle != null && p.MainWindowTitle.IndexOf("iKVM Viewer", StringComparison.OrdinalIgnoreCase) >= 0)
                        return p;
                }
                catch { }
            }
            return null;
        }

        private static bool SafeHasExited(Process p)
        {
            try { return p.HasExited; } catch { return true; }
        }

        private void KillStrayProcesses()
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string name = p.ProcessName.ToLowerInvariant();
                    if (name.EndsWith("_stunnel") || name == "stunnel")
                    {
                        string exe = "";
                        try { exe = p.MainModule.FileName; } catch { }
                        if (exe.Length == 0 || exe.StartsWith(_sessions, StringComparison.OrdinalIgnoreCase))
                        {
                            Log("kill stale stunnel pid=" + p.Id);
                            p.Kill();
                        }
                    }
                }
                catch { }
            }
        }

        private void StopAll(bool userRequested)
        {
            _poll.Stop();
            _waiting = false;

            try { if (_kvmWindow != null && !SafeHasExited(_kvmWindow)) _kvmWindow.Kill(); } catch { }
            try { if (_stage1 != null && !SafeHasExited(_stage1)) _stage1.Kill(); } catch { }
            _kvmWindow = null;
            _stage1 = null;

            KillStrayProcesses();
            _launchBtn.Enabled = true;
            _stopBtn.Enabled = false;
            if (userRequested)
            {
                SetStatus("status.stopped");
                Log("stopped by user");
            }
        }

        private static string Newest(string pattern)
        {
            try
            {
                var files = Directory.GetFiles(Path.GetDirectoryName(pattern), Path.GetFileName(pattern));
                if (files.Length == 0) return "";
                Array.Sort(files, delegate(string a, string b) { return File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)); });
                return files[0];
            }
            catch { return ""; }
        }

        private static void TryDelete(string entry)
        {
            try
            {
                if (Directory.Exists(entry)) Directory.Delete(entry, true);
                else File.Delete(entry);
            }
            catch { }
        }
    }

    /// <summary>
    /// Достаёт клиентские файлы вендора с самого BMC. В репозитории их нет:
    /// они принадлежат вендору и не распространяются вместе с программой.
    /// Сначала пробуется обычный .jar, если его нет (типичный случай для
    /// AST2400/2500/2600) — .jar.pack.gz, который распаковывает unpack200
    /// из комплекта Java 8.
    /// </summary>
    internal static class ClientFiles
    {
        public static string FindJava(string bundleDir)
        {
            string bundled = Path.Combine(bundleDir, @"jre8\bin\java.exe");
            if (File.Exists(bundled)) return bundled;

            foreach (var c in new[]
            {
                @"C:\Program Files\SUPERMICRO\IPMIView\jre8\bin\java.exe",
                @"C:\Program Files (x86)\SUPERMICRO\IPMIView\jre8\bin\java.exe",
                @"C:\Program Files\Java\jre1.8.0_451\bin\java.exe",
                @"C:\Program Files (x86)\Java\jre1.8.0_451\bin\java.exe"
            })
            {
                try { if (File.Exists(c)) return c; } catch { }
            }

            try
            {
                foreach (var root in new[] { @"C:\Program Files", @"C:\Program Files (x86)" })
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var exe in Directory.GetFiles(root, "java.exe", SearchOption.AllDirectories))
                    {
                        string low = exe.ToLowerInvariant();
                        if ((low.Contains(@"\jre8\") || low.Contains("1.8.0") || low.Contains(@"\jdk8\")) &&
                            low.EndsWith(@"\bin\java.exe")) return exe;
                    }
                }
            }
            catch { }
            return "";
        }

        public static void Ensure(string jnlpPath, string dataDir, string javaExe, Language lang,
                                  Action<string> log, Action preparing)
        {
            var doc = new XmlDocument();
            doc.Load(jnlpPath);
            var cb = doc.SelectSingleNode("/jnlp/@codebase");
            if (cb == null) throw new Exception("JNLP has no codebase attribute");
            string host = new Uri(cb.Value).Host;

            var jars = new List<string>();
            var natives = new List<string>();
            bool hasMain = false;

            foreach (XmlNode n in doc.SelectNodes("//resources/jar"))
            {
                string href = Attr(n, "href");
                if (href == null) continue;
                jars.Add(href);
                if (Attr(n, "main") == "true") hasMain = true;
            }
            foreach (XmlNode n in doc.SelectNodes("//resources/nativelib"))
            {
                string href = Attr(n, "href");
                if (href != null && href.IndexOf("win", StringComparison.OrdinalIgnoreCase) >= 0) natives.Add(href);
            }
            if (jars.Count == 0) throw new Exception("JNLP lists no client jar");

            Directory.CreateDirectory(dataDir);
            bool missing = false;
            foreach (var name in jars) if (!File.Exists(Path.Combine(dataDir, name))) missing = true;
            foreach (var name in natives) if (!File.Exists(Path.Combine(dataDir, name))) missing = true;
            if (!missing) return;

            preparing();
            log("preparing client files from " + host);

            foreach (var name in jars) EnsureFile(name, host, dataDir, javaExe, lang, log);
            foreach (var name in natives)
            {
                EnsureFile(name, host, dataDir, javaExe, lang, log);
                ExtractNatives(Path.Combine(dataDir, name), dataDir, log);
            }
            log(hasMain ? "client files ready" : "warning: no main jar in JNLP");
        }

        private static string Attr(XmlNode node, string name)
        {
            if (node.Attributes == null) return null;
            var a = node.Attributes[name];
            return a == null ? null : a.Value;
        }

        private static void EnsureFile(string name, string host, string dataDir, string javaExe,
                                       Language lang, Action<string> log)
        {
            string target = Path.Combine(dataDir, name);
            if (File.Exists(target)) return;

            string plain = "http://" + host + "/" + name;
            try
            {
                Download(plain, target);
                log("downloaded: " + name);
                return;
            }
            catch { }

            string packed = target + ".pack.gz";
            Download(plain + ".pack.gz", packed);
            Unpack200(packed, target, javaExe, lang);
            TryDelete(packed);
            log("unpacked: " + name);
        }

        private static void Download(string url, string target)
        {
            ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 60000;
            req.ReadWriteTimeout = 180000;
            req.UserAgent = "legacy-kvm-launcher";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var input = resp.GetResponseStream())
            using (var output = File.Create(target))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, read);
            }
        }

        private static void Unpack200(string packed, string target, string javaExe, Language lang)
        {
            string dir = Path.GetDirectoryName(javaExe) ?? "";
            string unpack = Path.Combine(dir, "unpack200.exe");
            if (!File.Exists(unpack)) throw new Exception(lang.T("msg.nounpack.text"));

            var psi = new ProcessStartInfo(unpack, "-r \"" + packed + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi)) p.WaitForExit();
            if (!File.Exists(target)) throw new Exception("unpack200 produced no output for " + Path.GetFileName(target));
        }

        private static void ExtractNatives(string jarPath, string dataDir, Action<string> log)
        {
            string nativeDir = Path.Combine(dataDir, "native");
            Directory.CreateDirectory(nativeDir);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(jarPath))
            {
                foreach (var entry in zip.Entries)
                {
                    if (!entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = Path.Combine(nativeDir, entry.Name);
                    using (var input = entry.Open())
                    using (var output = File.Create(target))
                    {
                        var buffer = new byte[81920];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, read);
                    }
                    log("native: " + entry.Name);
                }
            }
        }

        private static void TryDelete(string entry)
        {
            try { if (File.Exists(entry)) File.Delete(entry); } catch { }
        }
    }
}



