using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace ModPack.PedImporter
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            using (var mutex = new Mutex(false, "Local\\ModPackPedImporter"))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) { MessageBox.Show("PedImporter уже запущен."); return; }
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new ImportForm(args.Contains("--setup")));
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    internal sealed class ImportForm : Form
    {
        private readonly TextBox modelsPath = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox gamePath = new TextBox { Dock = DockStyle.Fill };
        private readonly ComboBox archiveChoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 172 };
        private string PackChoice { get { return archiveChoice.SelectedIndex == 1 ? "addonpeds" :
            archiveChoice.SelectedIndex == 2 ? "pedselector" : ""; } }
        private readonly TextBox codeWalkerPath = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox metadataPath = new TextBox { Dock = DockStyle.Fill };
        private readonly DataGridView grid = new DataGridView { Dock = DockStyle.Fill, AutoGenerateColumns = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        private readonly TextBox progress = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical };
        private readonly Button scan = new Button { Text = "Проверить модели", AutoSize = true };
        private readonly Button install = new Button { Text = "Предпросмотр установки", AutoSize = true };
        private readonly Button undo = new Button { Text = "Восстановление и откат", AutoSize = true };
        private List<PedModel> models = new List<PedModel>();
        private bool installing;

        public ImportForm(bool setup)
        {
            Text = "ModPack - Установка педов";
            MinimumSize = new Size(1000, 510);
            Size = new Size(1200, 660);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 7 };
            for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
            layout.Controls.Add(PathRow("Папка моделей", modelsPath, false), 0, 0);
            layout.Controls.Add(PathRow("Папка GTA V", gamePath, false), 0, 1);
            layout.Controls.Add(PathRow("CodeWalker (ZIP / DLL)", codeWalkerPath, true), 0, 2);
            layout.Controls.Add(PathRow("Список ap_m.xml", metadataPath, true), 0, 3);
            grid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = "Selected", HeaderText = "Выбрать", FillWeight = 40 });
            foreach (string field in new[] { "Name", "Files", "Streamed", "Status", "ArchiveStatus", "RegistrationStatus", "FavoriteStatus" })
            {
                if (field == "Streamed")
                {
                    grid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = field, HeaderText = "Streamed", FillWeight = 50 });
                    continue;
                }
                grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = field,
                    HeaderText = field == "Name" ? "Модель" : field == "Files" ? "Файлов" :
                        field == "Status" ? "Файлы" : field == "ArchiveStatus" ? "Архив" :
                        field == "RegistrationStatus" ? "Регистрация" : field == "FavoriteStatus" ? "Избранное" : field,
                    FillWeight = field == "Files" ? 50 : field == "Name" ? 140 : 100,
                    ReadOnly = true });
            }
            var typeColumn = new DataGridViewComboBoxColumn { DataPropertyName = "PedType", HeaderText = "Тип педа", FillWeight = 65 };
            typeColumn.Items.AddRange("Male", "Female");
            grid.Columns.Add(typeColumn);
            grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            layout.Controls.Add(grid, 0, 4);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0), WrapContents = false };
            modelsPath.TextChanged += (s, e) => { models = new List<PedModel>(); grid.DataSource = null; };
            scan.Click += (s, e) => Run(() => {
                models = Catalog.Scan(modelsPath.Text);
                grid.DataSource = models;
                RefreshFavorites();
                SavePaths();
                progress.AppendText("Найдено моделей: " + models.Count + Environment.NewLine);
            });
            install.Click += async (s, e) => await Install();
            undo.Click += async (s, e) => await Restore();
            archiveChoice.Items.AddRange(new[] { "Архив автоматически", "AddonPeds", "Ped Selector" });
            archiveChoice.SelectedIndex = 0;
            gamePath.TextChanged += (s, e) => archiveChoice.SelectedIndex = 0;
            actions.Controls.AddRange(new Control[] { archiveChoice, scan, install, undo });
            layout.Controls.Add(actions, 0, 5);
            layout.Controls.Add(progress, 0, 6);
            Controls.Add(layout);
            FormClosing += (s, e) => { if (installing) { e.Cancel = true; MessageBox.Show("Дождитесь завершения установки.", Text); } };
            Run(LoadPaths);
            if (setup) Shown += async (s, e) => await Setup();
        }

        private static string BundleRoot { get { return Path.GetFullPath(Path.Combine(Application.StartupPath, "..", "..")); } }

        private async Task Setup()
        {
            installing = true;
            Controls[0].Enabled = false;
            progress.AppendText("Подготавливаю CodeWalker 30 dev46 от dexyfex. Проверяю SHA-256." + Environment.NewLine +
                CodeWalkerPackage.Page + Environment.NewLine);
            try
            {
                string bundled = Path.Combine(BundleRoot, "Files", "CodeWalker30_dev46.zip");
                string path = await Task.Run(() => CodeWalkerPackage.Install(bundled));
                codeWalkerPath.Text = path;
                SavePaths();
                progress.AppendText("CodeWalker готов. " + Environment.NewLine);
                if (!File.Exists(metadataPath.Text))
                    progress.AppendText("Не найден список ap_m.xml. Для регистрации нужен действующий список из редактора педов." + Environment.NewLine);
                if (string.IsNullOrWhiteSpace(gamePath.Text))
                    progress.AppendText("Укажите папку GTA V с установленным AddonPeds или Ped Selector." + Environment.NewLine);
                else
                {
                    try
                    {
                        var pack = Catalog.ResolvePack(gamePath.Text, PackChoice);
                        progress.AppendText("Найден архив " + Catalog.ArchivePath(gamePath.Text, pack) + Environment.NewLine);
                    }
                    catch (Exception ex) { progress.AppendText(ex.Message + Environment.NewLine); }
                    if (!File.Exists(Path.Combine(gamePath.Text, "scripts", "PedSelector.dll")))
                        progress.AppendText("В scripts не найден PedSelector.dll. Проверьте папку игры и установку меню." + Environment.NewLine);
                }
                progress.AppendText("Выберите папку моделей и нажмите «Проверить модели»." + Environment.NewLine);
            }
            catch (Exception ex)
            {
                ToolData.Log(ex.ToString());
                MessageBox.Show(this, ex.Message + "\nМожно выбрать ZIP CodeWalker 30 dev46 или CodeWalker.Core.dll через «Обзор».",
                    "Подготовка CodeWalker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { Controls[0].Enabled = true; installing = false; }
        }

        private Control PathRow(string label, TextBox field, bool file)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            row.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            row.Controls.Add(field, 1, 0);
            var browse = new Button { Text = "Обзор", Dock = DockStyle.Fill };
            browse.Click += (s, e) => {
                if (file)
                {
                    using (var dialog = new OpenFileDialog { FileName = Path.GetFileName(field.Text),
                        Filter = field == codeWalkerPath ? "CodeWalker 30 dev46|*.zip;CodeWalker.Core.dll" :
                            "ap_m.xml|ap_m.xml|Все файлы|*.*" })
                        if (dialog.ShowDialog() == DialogResult.OK) field.Text = dialog.FileName;
                }
                else using (var dialog = new FolderBrowserDialog { SelectedPath = field.Text })
                    if (dialog.ShowDialog() == DialogResult.OK) field.Text = dialog.SelectedPath;
                Run(SavePaths);
            };
            row.Controls.Add(browse, 2, 0);
            return row;
        }

        private void RefreshFavorites()
        {
            if (models.Count == 0 || string.IsNullOrWhiteSpace(gamePath.Text)) return;
            if (File.Exists(Path.Combine(gamePath.Text, "menyooStuff", "FavouritePeds.xml")))
                Catalog.UpdateFavoriteStatuses(gamePath.Text, models);
            else foreach (var model in models) model.FavoriteStatus = "Нет XML, пропуск";
            grid.Refresh();
        }

        private async Task Restore()
        {
            if (installing) return;
            string job = null;
            try
            {
                string game = Path.GetFullPath(gamePath.Text);
                string metadata = Path.GetFullPath(metadataPath.Text);
                string pack = Catalog.ResolvePack(game, PackChoice);
                string archive = Catalog.ArchivePath(game, pack);
                bool pending = File.Exists(archive + ".pedimporter-transaction.xml");
                string receipt = archive + (pending ? ".pedimporter-transaction.xml" : ".pedimporter-last.xml");
                if (!File.Exists(receipt)) throw new InvalidOperationException("Для этой папки GTA нет записи об установке, которую можно откатить.");
                byte[] bytes = File.ReadAllBytes(receipt);
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                XElement info;
                using (var stream = new MemoryStream(bytes)) info = XDocument.Load(stream).Root;
                string names = (string)info.Attribute("models") ?? "";
                if (names.Length > 320) names = names.Substring(0, 320) + "…";
                string question = (pending ? "Восстановить файлы после прерванной установки?" : "Отменить последнюю установку целиком?") +
                    "\n" + (string)info.Attribute("date") + "\n" + names + "\n\n" +
                    string.Join("\n", info.Elements("File").Select(f => (string)f.Attribute("target"))) +
                    "\n\nЕсли файлы изменены вручную, восстановление остановится.";
                if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                installing = true;
                Controls[0].Enabled = false;
                job = Path.Combine(ToolData.DirectoryPath, "restore-" + Guid.NewGuid().ToString("N") + ".xml");
                new XDocument(new XElement("Job", new XElement("Game", game), new XElement("Pack", pack), new XElement("Metadata", metadata))).Save(job);
                var messages = new Progress<string>(message => { progress.AppendText(message + Environment.NewLine); ToolData.Log(message); });
                await Task.Run(() => InstallerWorker.Execute(job, null, null, pending, messages, pending ? null : hash));
                models.Clear();
                grid.DataSource = null;
                MessageBox.Show(this, "Восстановление завершено. Проверьте модели заново.", Text);
            }
            catch (Exception ex) { ToolData.Log(ex.ToString()); MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally
            {
                installing = false;
                Controls[0].Enabled = true;
                if (job != null && File.Exists(job)) File.Delete(job);
            }
        }

        private async Task Install()
        {
            if (installing) return;
            string job = null;
            string planPath = null;
            try
            {
                grid.EndEdit();
                string pack = Catalog.ResolvePack(gamePath.Text, PackChoice);
                if (File.Exists(Catalog.ArchivePath(gamePath.Text, pack) + ".pedimporter-transaction.xml"))
                    throw new InvalidOperationException("Обнаружена прерванная запись. Сначала нажмите «Восстановление и откат».");
                if (Process.GetProcessesByName("GTA5").Length > 0 ||
                    Process.GetProcessesByName("GTA5_Enhanced").Length > 0 ||
                    Process.GetProcessesByName("AddonPeds Editor").Length > 0)
                    throw new InvalidOperationException("Закройте GTA V и AddonPeds Editor перед установкой.");
                var selected = models.Where(m => m.Selected && m.Valid).ToList();
                if (selected.Count == 0) throw new InvalidOperationException("Сначала выберите модели с полным набором файлов.");
                var missingType = selected.FirstOrDefault(m => m.PedType != "Male" && m.PedType != "Female");
                if (missingType != null) throw new InvalidOperationException("Выберите Male или Female для " + missingType.Name + ".");
                if (!File.Exists(codeWalkerPath.Text)) throw new FileNotFoundException("Укажите ZIP CodeWalker 30 dev46 или CodeWalker.Core.dll.");
                if (!File.Exists(metadataPath.Text)) throw new FileNotFoundException("Укажите действующий список регистрации ap_m.xml из редактора педов.");
                SavePaths();
                job = Path.Combine(ToolData.DirectoryPath, "job-" + Guid.NewGuid().ToString("N") + ".xml");
                planPath = job + ".plan.xml";
                new XDocument(new XElement("Job", new XElement("Game", Path.GetFullPath(gamePath.Text)),
                    new XElement("Pack", pack),
                    new XElement("Source", Path.GetFullPath(modelsPath.Text)),
                    new XElement("CodeWalkerCore", Path.GetFullPath(codeWalkerPath.Text)),
                    new XElement("Metadata", Path.GetFullPath(metadataPath.Text)),
                    selected.Select(m => new XElement("Ped", new XAttribute("name", m.Name),
                        new XAttribute("type", m.PedType), new XAttribute("streamed", m.Streamed))))).Save(job);
                installing = true;
                foreach (Control control in Controls[0].Controls) control.Enabled = false;
                var messages = new Progress<string>(message => {
                    progress.AppendText(message + Environment.NewLine);
                    ToolData.Log(message);
                });
                string jobPath = job;
                string previewPath = planPath;
                progress.AppendText("Проверяю модели, регистрацию и свободное место..." + Environment.NewLine);
                await Task.Run(() => InstallerWorker.Execute(jobPath, previewPath, null, false, messages));
                var plan = XDocument.Load(planPath);
                foreach (var row in plan.Root.Elements("Ped"))
                {
                    var model = selected.First(m => m.Name.Equals((string)row.Attribute("name"), StringComparison.OrdinalIgnoreCase));
                    model.ArchiveStatus = (string)row.Attribute("archive");
                    model.RegistrationStatus = (string)row.Attribute("registration");
                    model.FavoriteStatus = (string)row.Attribute("favorite");
                    model.Status = "Ресурсы проверены";
                }
                grid.Refresh();
                using (var preview = new PlanPreview(plan))
                    if (preview.ShowDialog(this) != DialogResult.OK) return;
                await Task.Run(() => InstallerWorker.Execute(jobPath, null, previewPath, false, messages));
                foreach (var model in selected)
                {
                    model.ArchiveStatus = "Уже установлен";
                    model.RegistrationStatus = "Уже зарегистрирован";
                }
                RefreshFavorites();
                MessageBox.Show("Установка завершена. Проверьте модели в игре. Для возврата есть кнопка «Восстановление и откат».", Text);
            }
            catch (Exception ex)
            {
                foreach (var model in models)
                {
                    model.ArchiveStatus = model.Valid ? "Не проверено" : "Недоступен";
                    model.RegistrationStatus = model.Valid ? "Не проверено" : "Недоступен";
                }
                grid.Refresh();
                ToolData.Log(ex.ToString());
                MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                installing = false;
                foreach (Control control in Controls[0].Controls) control.Enabled = true;
                if (job != null && File.Exists(job)) File.Delete(job);
                if (planPath != null && File.Exists(planPath)) File.Delete(planPath);
            }
        }

        private void LoadPaths()
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string home = BundleRoot;
            string bundled = Path.Combine(home, "Files", "CodeWalker30_dev46.zip");
            if (File.Exists(bundled)) codeWalkerPath.Text = bundled;
            else if (File.Exists(CodeWalkerPackage.CachedZip)) codeWalkerPath.Text = CodeWalkerPackage.CachedZip;
            string[] candidates = { Path.Combine(home, "CodeWalker"), Path.Combine(home, "CodeWalker30_dev46"),
                Path.Combine(desktop, "CodeWalker30_dev46"), Path.Combine(desktop, "CodeWalker") };
            if (string.IsNullOrEmpty(codeWalkerPath.Text))
                codeWalkerPath.Text = candidates.Select(dir => Path.Combine(dir, "CodeWalker.Core.dll")).FirstOrDefault(File.Exists) ?? "";
            string game = Path.GetFullPath(Path.Combine(home, "..", "..", "..", ".."));
            if (File.Exists(Path.Combine(game, "GTA5.exe"))) gamePath.Text = game;
            else
            {
                string steam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "Steam", "steamapps", "common", "Grand Theft Auto V");
                if (File.Exists(Path.Combine(steam, "GTA5.exe"))) gamePath.Text = steam;
            }
            metadataPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Rockstar Games", "GTA V", "UserMods", "ap_m.xml");
            string path = Path.Combine(ToolData.DirectoryPath, "Settings.xml");
            if (!File.Exists(path)) return;
            var xml = XDocument.Load(path);
            modelsPath.Text = (string)xml.Root.Element("Models") ?? "";
            string savedGame = (string)xml.Root.Element("Game");
            string savedCore = (string)xml.Root.Element("CodeWalkerCore");
            string savedMetadata = (string)xml.Root.Element("Metadata");
            if (Directory.Exists(savedGame) && !File.Exists(Path.Combine(game, "GTA5.exe"))) gamePath.Text = savedGame;
            if (!File.Exists(bundled) && File.Exists(savedCore)) codeWalkerPath.Text = savedCore;
            if (File.Exists(savedMetadata)) metadataPath.Text = savedMetadata;
        }

        private void SavePaths()
        {
            string path = Path.Combine(ToolData.DirectoryPath, "Settings.xml");
            string temp = path + ".tmp";
            new XDocument(new XElement("Settings", new XElement("Models", modelsPath.Text),
                new XElement("Game", gamePath.Text), new XElement("CodeWalkerCore", codeWalkerPath.Text),
                new XElement("Metadata", metadataPath.Text))).Save(temp);
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak"); else File.Move(temp, path);
        }

        private void Run(Action action)
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }

    internal sealed class PlanPreview : Form
    {
        public PlanPreview(XDocument plan)
        {
            Text = "Проверка перед установкой";
            Size = new Size(1000, 560);
            MinimumSize = new Size(780, 420);
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 3, ColumnCount = 1 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            bool spaceOk = (string)plan.Root.Attribute("spaceOk") == "true";
            var drives = plan.Root.Elements("Drive").Select(d => {
                long required = (long)d.Attribute("requiredBytes");
                long free = (long)d.Attribute("freeBytes");
                return (string)d.Attribute("root") + ": нужно " + (required / 1048576) +
                    " МБ, свободно " + (free / 1048576) + " МБ";
            }).ToArray();
            string summary = "Моделей: " + plan.Root.Elements("Ped").Count() +
                ((string)plan.Root.Attribute("selector") == "true" ? ". Ped Selector найден." : ". PedSelector.dll не найден, проверьте установку селектора.") +
                "\nАрхив: " + (string)plan.Root.Attribute("archivePath") + "\nРегистрация: " + (string)plan.Root.Attribute("metadata") + "\n" +
                (drives.Length == 0 ? "Запись не требуется." : string.Join("; ", drives)) +
                (spaceOk ? "" : "\nНедостаточно места для установки и резервных копий.");
            layout.Controls.Add(new Label { Text = summary, Dock = DockStyle.Fill }, 0, 0);
            var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
                AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
            grid.Columns.Add("name", "Модель");
            grid.Columns.Add("type", "Тип");
            grid.Columns.Add("streamed", "Streamed");
            grid.Columns.Add("archive", "Архив педов");
            grid.Columns.Add("registration", "Регистрация");
            grid.Columns.Add("favorite", "Избранное Menyoo");
            foreach (var row in plan.Root.Elements("Ped"))
                grid.Rows.Add((string)row.Attribute("name"), (string)row.Attribute("type"), (string)row.Attribute("streamed"), (string)row.Attribute("archive"),
                    (string)row.Attribute("registration"), (string)row.Attribute("favorite"));
            layout.Controls.Add(grid, 0, 1);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var confirm = new Button { Text = "Установить", AutoSize = true, DialogResult = DialogResult.OK, Enabled = spaceOk && drives.Length > 0 };
            var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
            actions.Controls.AddRange(new Control[] { confirm, cancel });
            layout.Controls.Add(actions, 0, 2);
            Controls.Add(layout);
            ActiveControl = cancel;
            CancelButton = cancel;
        }
    }

    internal static class InstallerWorker
    {
        public static void Execute(string job, string planOutput, string approvedPlan, bool recoverOnly, IProgress<string> progress, string undoHash = null)
        {
            string script = Path.Combine(Application.StartupPath, "InstallPedBatch.ps1");
            if (!File.Exists(script)) throw new FileNotFoundException("Не найден скрипт установки PedImporter.", script);
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            var errors = new StringBuilder();
            using (var process = new Process { StartInfo = new ProcessStartInfo {
                FileName = powershell,
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Job \"" + job + "\"" +
                    (planOutput == null ? "" : " -PlanOutput \"" + planOutput + "\"") +
                    (approvedPlan == null ? "" : " -ApprovedPlan \"" + approvedPlan + "\"") +
                    (recoverOnly ? " -RecoverOnly" : "") + (undoHash == null ? "" : " -UndoHash " + undoHash),
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true } })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) progress.Report(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (errors) errors.AppendLine(e.Data); } };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                // Large archives and recovery can take a long time. Never kill a writer during replacement.
                while (!process.WaitForExit(60000)) progress.Report("Обработка продолжается. Дождитесь окончания операции.");
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    string detail;
                    lock (errors) detail = errors.ToString().Trim();
                    const string marker = "PED_IMPORT_ERROR: ";
                    if (detail.StartsWith(marker, StringComparison.Ordinal))
                    {
                        ToolData.Log(detail);
                        detail = detail.Substring(marker.Length).Split('\r', '\n')[0];
                    }
                    throw new InvalidOperationException(detail.Length > 0 ? detail : "Установка завершилась с ошибкой. См. Import.log.");
                }
            }
        }

    }

    internal static class ToolData
    {
        public static string DirectoryPath
        {
            get {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ModPack", "PedImporter");
                Directory.CreateDirectory(path);
                return path;
            }
        }
        public static void Log(string message)
        {
            try { File.AppendAllText(Path.Combine(DirectoryPath, "Import.log"),
                DateTime.Now.ToString("o") + " " + message + Environment.NewLine); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
