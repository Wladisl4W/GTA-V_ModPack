using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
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
        private static void Main()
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
                    Application.Run(new ImportForm());
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    internal sealed class ImportForm : Form
    {
        private readonly TextBox modelsPath = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox gamePath = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox codeWalkerPath = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox metadataPath = new TextBox { Dock = DockStyle.Fill };
        private readonly DataGridView grid = new DataGridView { Dock = DockStyle.Fill, AutoGenerateColumns = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        private readonly TextBox progress = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical };
        private readonly Button scan = new Button { Text = "Проверить модели", AutoSize = true };
        private readonly Button install = new Button { Text = "Установить выбранных", AutoSize = true };
        private List<PedModel> models = new List<PedModel>();
        private bool installing;

        public ImportForm()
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
            layout.Controls.Add(PathRow("CodeWalker.Core.dll", codeWalkerPath, true), 0, 2);
            layout.Controls.Add(PathRow("AddonPeds ap_m.xml", metadataPath, true), 0, 3);
            grid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = "Selected", HeaderText = "Выбрать", FillWeight = 40 });
            foreach (string field in new[] { "Name", "Files", "Streamed", "Status", "ArchiveStatus", "RegistrationStatus", "FavoriteStatus" })
                grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = field,
                    HeaderText = field == "Name" ? "Модель" : field == "Files" ? "Файлов" :
                        field == "Status" ? "Файлы" : field == "ArchiveStatus" ? "Архив" :
                        field == "RegistrationStatus" ? "Регистрация" : field == "FavoriteStatus" ? "Избранное" : field,
                    FillWeight = field == "Files" || field == "Streamed" ? 50 : field == "Name" ? 140 : 100,
                    ReadOnly = true });
            var typeColumn = new DataGridViewComboBoxColumn { DataPropertyName = "PedType", HeaderText = "Тип педа", FillWeight = 65 };
            typeColumn.Items.AddRange("", "Male", "Female");
            grid.Columns.Add(typeColumn);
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
            actions.Controls.AddRange(new Control[] { scan, install });
            layout.Controls.Add(actions, 0, 5);
            layout.Controls.Add(progress, 0, 6);
            Controls.Add(layout);
            FormClosing += (s, e) => { if (installing) { e.Cancel = true; MessageBox.Show("Дождитесь завершения установки.", Text); } };
            Run(LoadPaths);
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
                        Filter = field == codeWalkerPath ? "CodeWalker.Core.dll|CodeWalker.Core.dll|Все файлы|*.*" :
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
            Catalog.UpdateFavoriteStatuses(gamePath.Text, models);
            grid.Refresh();
        }

        private async Task Install()
        {
            if (installing) return;
            string job = null;
            string planPath = null;
            try
            {
                grid.EndEdit();
                if (Process.GetProcessesByName("GTA5").Length > 0 ||
                    Process.GetProcessesByName("GTA5_Enhanced").Length > 0 ||
                    Process.GetProcessesByName("AddonPeds Editor").Length > 0)
                    throw new InvalidOperationException("Закройте GTA V и AddonPeds Editor перед установкой.");
                var selected = models.Where(m => m.Selected && m.Valid).ToList();
                if (selected.Count == 0) throw new InvalidOperationException("Сначала выберите модели с полным набором файлов.");
                var missingType = selected.FirstOrDefault(m => m.PedType != "Male" && m.PedType != "Female");
                if (missingType != null) throw new InvalidOperationException("Выберите Male или Female для " + missingType.Name + ".");
                if (!File.Exists(codeWalkerPath.Text)) throw new FileNotFoundException("Укажите CodeWalker.Core.dll.");
                if (!File.Exists(metadataPath.Text)) throw new FileNotFoundException("Укажите действующий AddonPeds ap_m.xml.");
                SavePaths();
                job = Path.Combine(ToolData.DirectoryPath, "job-" + Guid.NewGuid().ToString("N") + ".xml");
                planPath = job + ".plan.xml";
                new XDocument(new XElement("Job", new XElement("Game", Path.GetFullPath(gamePath.Text)),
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
                MessageBox.Show("Установка завершена. Проверьте педов в Menyoo после запуска GTA V.", Text);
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
            codeWalkerPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "CodeWalker30_dev46", "CodeWalker.Core.dll");
            metadataPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Rockstar Games", "GTA V", "UserMods", "ap_m.xml");
            string path = Path.Combine(ToolData.DirectoryPath, "Settings.xml");
            if (!File.Exists(path)) return;
            var xml = XDocument.Load(path);
            modelsPath.Text = (string)xml.Root.Element("Models") ?? "";
            gamePath.Text = (string)xml.Root.Element("Game") ?? "";
            codeWalkerPath.Text = (string)xml.Root.Element("CodeWalkerCore") ?? codeWalkerPath.Text;
            metadataPath.Text = (string)xml.Root.Element("Metadata") ?? metadataPath.Text;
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
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            bool spaceOk = (string)plan.Root.Attribute("spaceOk") == "true";
            var drives = plan.Root.Elements("Drive").Select(d => {
                long required = (long)d.Attribute("requiredBytes");
                long free = (long)d.Attribute("freeBytes");
                return (string)d.Attribute("root") + ": нужно " + (required / 1048576) +
                    " МБ, свободно " + (free / 1048576) + " МБ";
            }).ToArray();
            string summary = "Выбрано моделей: " + plan.Root.Elements("Ped").Count() +
                ". Просмотрите действия для каждой модели.\n" +
                (drives.Length == 0 ? "Запись не требуется." : string.Join("; ", drives)) +
                (spaceOk ? "" : "\nНедостаточно места для установки и резервных копий.");
            layout.Controls.Add(new Label { Text = summary, Dock = DockStyle.Fill }, 0, 0);
            var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
                AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
            grid.Columns.Add("name", "Модель");
            grid.Columns.Add("archive", "Архив AddonPeds");
            grid.Columns.Add("registration", "Регистрация");
            grid.Columns.Add("favorite", "Избранное Menyoo");
            foreach (var row in plan.Root.Elements("Ped"))
                grid.Rows.Add((string)row.Attribute("name"), (string)row.Attribute("archive"),
                    (string)row.Attribute("registration"), (string)row.Attribute("favorite"));
            layout.Controls.Add(grid, 0, 1);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var confirm = new Button { Text = "Установить", AutoSize = true, DialogResult = DialogResult.OK, Enabled = spaceOk };
            var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
            actions.Controls.AddRange(new Control[] { confirm, cancel });
            layout.Controls.Add(actions, 0, 2);
            Controls.Add(layout);
            AcceptButton = spaceOk ? confirm : cancel;
            CancelButton = cancel;
        }
    }

    internal static class InstallerWorker
    {
        public static void Execute(string job, string planOutput, string approvedPlan, bool recoverOnly, IProgress<string> progress)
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
                    (recoverOnly ? " -RecoverOnly" : ""),
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true } })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) progress.Report(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (errors) errors.AppendLine(e.Data); } };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                var clock = Stopwatch.StartNew();
                var limit = TimeSpan.FromMinutes(recoverOnly ? 10 : planOutput == null ? 20 : 5);
                while (!process.WaitForExit(1000))
                {
                    if (clock.Elapsed < limit) continue;
                    if (!process.HasExited) process.Kill();
                    if (!process.WaitForExit(30000))
                        throw new TimeoutException("Процесс установки не остановился. Проверьте Import.log.");
                    if (planOutput != null)
                        throw new TimeoutException("Предварительная проверка превысила 5 минут и остановлена.");
                    if (recoverOnly)
                        throw new TimeoutException("Восстановление превысило 10 минут. Журнал и копии сохранены; проверьте Import.log.");
                    try
                    {
                        progress.Report("Установка превысила 20 минут. Восстанавливаю файлы из журнала...");
                        Execute(job, null, null, true, progress);
                        CleanupStage(job);
                    }
                    catch (Exception ex)
                    {
                        throw new TimeoutException("Установка остановлена; восстановление не подтверждено: " + ex.Message);
                    }
                    throw new TimeoutException("Установка превысила 20 минут и остановлена. Исходные файлы восстановлены.");
                }
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    string detail;
                    lock (errors) detail = errors.ToString().Trim();
                    throw new InvalidOperationException(detail.Length > 0 ? detail : "Установка завершилась с ошибкой. См. Import.log.");
                }
            }
        }

        private static void CleanupStage(string job)
        {
            string manifest = job + ".stage";
            if (!File.Exists(manifest)) return;
            var xml = XDocument.Load(job);
            string game = (string)xml.Root.Element("Game");
            string archive = Path.Combine(game, "mods", "update", "x64", "dlcpacks", "addonpeds", "dlc.rpf");
            string metadata = (string)xml.Root.Element("Metadata");
            string favorite = Path.Combine(game, "menyooStuff", "FavouritePeds.xml");
            string[] bases = { Path.GetFullPath(archive), Path.GetFullPath(metadata), Path.GetFullPath(favorite) };
            foreach (string line in File.ReadAllLines(manifest))
            {
                string path = Path.GetFullPath(line);
                if (!bases.Any(b => path.StartsWith(b + ".pedimporter-", StringComparison.OrdinalIgnoreCase)) ||
                    !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Неожиданный путь временного файла: " + path);
                if (File.Exists(path)) File.Delete(path);
            }
            File.Delete(manifest);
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
            File.AppendAllText(Path.Combine(DirectoryPath, "Import.log"),
                DateTime.Now.ToString("o") + " " + message + Environment.NewLine);
        }
    }
}
