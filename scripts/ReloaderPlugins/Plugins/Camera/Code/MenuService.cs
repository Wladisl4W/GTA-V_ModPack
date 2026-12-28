using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;

namespace ModPack.Camera.Services
{
    public class MenuService
    {
        public NativeMenu MainMenu { get; private set; }
        public NativeMenu FollowOptionsMenu { get; private set; }
        public NativeMenu SavedPathsMenu { get; private set; }
        public NativeMenu NodeEditorMenu { get; private set; }
        private NativeMenu _nodesMenu;
        private NativeMenu _resetConfirmMenu;
        private NativeMenu _overwriteMenu;
        private NativeMenu _randomPathsMenu;
        private NativeMenu _blurMenu;
        private NativeItem _overwriteItem;
        private readonly HashSet<string> _randomSelection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Random _random = new Random();

        private NativeItem _startItem;
        private NativeItem _setupNodesItem;
        private NativeItem _savePathItem;
        private NativeItem _loadPathItem;
        private NativeItem _resetItem;
        private NativeItem _editNodesItem;
        private NativeCheckboxItem _followCameraCheckbox;
        private NativeCheckboxItem _depthOfFieldCheckbox;
        private NativeCheckboxItem _blurForegroundCheckbox;
        private NativeSliderItem _blurStrengthSlider;
        private NativeSliderItem _focusWidthSlider;
        private NativeSliderItem _focusSpeedSlider;
        private NativeSliderItem _focusDistanceSlider;
        private NativeSliderItem _focusOffsetSlider;

        private NativeListItem<string> _speedListItem;
        private NativeListItem<string> _followDurationListItem;
        private NativeListItem<string> _followGravityListItem;
        private NativeListItem<string> _followHitForceListItem;

        private readonly List<NativeMenu> _pathSubMenus = new List<NativeMenu>();
        private readonly List<NativeMenu> _nodeSubMenus = new List<NativeMenu>();
        private readonly List<NativeMenu> _pendingSubMenuRemovals = new List<NativeMenu>();
        private readonly Dictionary<NativeMenu, NativeMenu> _pathParents = new Dictionary<NativeMenu, NativeMenu>();
        private readonly Dictionary<NativeMenu, int> _pathIndices = new Dictionary<NativeMenu, int>();

        private string _savedPathsSearch = "";
        private string _randomPathsSearch = "";
        private int _lastSelectedNodeIndex = -1;
        private SplineCamera.NodeSnapshot _deletedNode;
        private int _deletedNodeIndex = -1;
        private int _undoNodeCount;

        private enum KeyboardState { None, Search, Rename, RandomSearch }
        private KeyboardState _keyboardState = KeyboardState.None;
        private string _renameTargetPath = "";

        private static readonly string[] NodeModeNames = { "Линейно", "Стоп", "Дуга", "Стоп линейно" };
        private static readonly object EditCameraTag = new object();
        private Action _updateStopControls;
        private static readonly string[] NodeColorNames = new string[]
        {
            "Белый", "Жёлтый", "Красный", "Оранжевый", "Зелёный",
            "Голубой", "Синий", "Фиолетовый", "Розовый", "Серый",
            "Бирюзовый", "Коричневый"
        };
        private static readonly Color[] NodeColorValues = new Color[]
        {
            Color.White, Color.Yellow, Color.Red, Color.Orange, Color.Lime,
            Color.Cyan, Color.DodgerBlue, Color.Purple, Color.DeepPink, Color.Gray,
            Color.Turquoise, Color.SaddleBrown
        };

        private static readonly int[] FollowDurationValues = new int[] { 3000, 5000, 7000, 10000, 15000 };
        private static readonly string[] FollowDurationLabels = new string[] { "3 с", "5 с", "7 с", "10 с", "15 с" };
        private static readonly int[] FollowGravityValues = new int[] { 0, 1, 2, 3 };
        private static readonly string[] FollowGravityLabels = new string[] { "Обычная", "Лёгкая", "Очень лёгкая", "Лунная" };
        private static readonly float[] FollowHitForceValues = new float[] { 0.25f, 0.50f, 0.75f, 1.00f, 1.50f, 2.00f, 2.50f, 3.00f };
        private static readonly string[] FollowHitForceLabels = new string[] { "x0.25", "x0.50", "x0.75", "x1.00", "x1.50", "x2.00", "x2.50", "x3.00" };

        public ObjectPool ActivePool { get; private set; }

        private readonly CameraService _cameraService;
        private readonly SaveService _saveService;
        private readonly InputService _inputService;
        private readonly FollowCameraService _followCameraService;

        public MenuService(CameraService cameraService, SaveService saveService, InputService inputService, FollowCameraService followCameraService)
        {
            if (cameraService == null) throw new ArgumentNullException("cameraService");
            if (saveService == null) throw new ArgumentNullException("saveService");
            if (inputService == null) throw new ArgumentNullException("inputService");
            if (followCameraService == null) throw new ArgumentNullException("followCameraService");
            _cameraService = cameraService;
            _saveService = saveService;
            _inputService = inputService;
            _followCameraService = followCameraService;
        }

        public void Initialize()
        {
            CreateFollowOptionsMenu();
            CreateSavedPathsMenu();
            _randomPathsMenu = new NativeMenu("Случайная пролётка", "Выберите 2-10 путей");
            CreateNodeEditorMenu();
            _nodesMenu = new NativeMenu("Узлы", "Создание и редактирование");
            CreateBlurMenu();
            CreateMainMenu();
            CreateConfirmationMenus();

            _saveService.OnOverwriteRequested += delegate(string name)
            {
                _overwriteItem.Description = "Заменить путь: " + name;
                _overwriteMenu.Visible = true;
            };

            _cameraService.OnNodeEditResumed += delegate(int editedNodeIndex)
            {
                try
                {
                    ClearNodeUndo();
                    _lastSelectedNodeIndex = editedNodeIndex;
                    RefreshNodeEditorMenu();
                    if (editedNodeIndex >= 0 && editedNodeIndex < _nodeSubMenus.Count)
                    {
                        var menu = _nodeSubMenus[editedNodeIndex];
                        menu.SelectedIndex = Math.Max(0, menu.Items.FindIndex(item => item.Tag == EditCameraTag));
                        menu.Visible = true;
                    }
                    else NodeEditorMenu.Visible = true;
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "MenuService: Error reopening node editor after resume");
                }
            };

            ActivePool = new ObjectPool();
            ActivePool.Add(MainMenu);
            ActivePool.Add(FollowOptionsMenu);
            ActivePool.Add(SavedPathsMenu);
            ActivePool.Add(_randomPathsMenu);
            ActivePool.Add(_blurMenu);
            ActivePool.Add(NodeEditorMenu);
            ActivePool.Add(_nodesMenu);
            ActivePool.Add(_resetConfirmMenu);
            ActivePool.Add(_overwriteMenu);

            RefreshSavedPathsMenu();
        }

        public void Process()
        {
            UpdateKeyboardInput();
            FlushSubMenuRemovals();
            if (ActivePool != null) ActivePool.Process();
            // Apply structural changes after LemonUI finishes processing the list.
            if (_updateStopControls != null)
            {
                var update = _updateStopControls;
                _updateStopControls = null;
                update();
            }
            if (_startItem != null)
                _startItem.Title = _cameraService.IsPlaybackRunning ? "~r~Остановить воспроизведение" : "Воспроизвести путь";
            if (_deletedNode != null && (_cameraService.SplineCamera == null ||
                _cameraService.SplineCamera.Nodes.Count != _undoNodeCount))
            {
                ClearNodeUndo();
                if (NodeEditorMenu.Visible) RefreshNodeEditorMenu();
            }
            if (NodeEditorMenu != null && NodeEditorMenu.Visible && _cameraService.SplineCamera != null)
                _cameraService.SplineCamera.DrawNodeMarkers(NodeEditorMenu.SelectedIndex - (_deletedNode != null ? 1 : 0));
        }

        private void ClearNodeUndo()
        {
            _deletedNode = null;
            _deletedNodeIndex = -1;
        }

        private void FlushSubMenuRemovals()
        {
            if (_pendingSubMenuRemovals.Count == 0) return;
            for (int i = _pendingSubMenuRemovals.Count - 1; i >= 0; i--)
            {
                var m = _pendingSubMenuRemovals[i];
                if (m.Visible) continue;
                if (ActivePool != null) ActivePool.Remove(m);
                _nodeSubMenus.Remove(m);
                _pathSubMenus.Remove(m);
                _pendingSubMenuRemovals.RemoveAt(i);
            }
        }

        private void UpdateKeyboardInput()
        {
            if (_keyboardState == KeyboardState.None) return;
            try
            {
                int status = Function.Call<int>(Hash.UPDATE_ONSCREEN_KEYBOARD);
                if (status == 0) return;
                KeyboardState state = _keyboardState;
                _keyboardState = KeyboardState.None;
                if (state == KeyboardState.RandomSearch)
                {
                    if (status != 2)
                    {
                        string query = Function.Call<string>(Hash.GET_ONSCREEN_KEYBOARD_RESULT);
                        _randomPathsSearch = (query ?? "").Trim();
                        RefreshRandomPathsMenu();
                    }
                    _randomPathsMenu.Visible = true;
                    return;
                }
                int selectedPath = SavedPathsMenu.SelectedIndex;
                foreach (var menu in _pathSubMenus)
                {
                    int index;
                    if (menu.Visible && _pathIndices.TryGetValue(menu, out index)) selectedPath = index;
                }
                if (status == 2)
                {
                    ReturnToSavedPaths(selectedPath);
                    return;
                }
                string input = Function.Call<string>(Hash.GET_ONSCREEN_KEYBOARD_RESULT);
                if (string.IsNullOrEmpty(input))
                {
                    if (state == KeyboardState.Search)
                    {
                        _savedPathsSearch = "";
                        RefreshSavedPathsMenu();
                    }
                    ReturnToSavedPaths(selectedPath);
                    return;
                }
                input = input.Trim();
                if (state == KeyboardState.Search)
                {
                    _savedPathsSearch = input;
                    RefreshSavedPathsMenu();
                    ReturnToSavedPaths(selectedPath);
                }
                else if (state == KeyboardState.Rename)
                {
                    if (_saveService.RenamePath(_renameTargetPath, input))
                        RefreshSavedPathsMenu();
                    ReturnToSavedPaths(selectedPath);
                }
            }
            catch (Exception ex)
            {
                _keyboardState = KeyboardState.None;
                Logger.Error(ex, "MenuService: Error in UpdateKeyboardInput");
            }
        }

        public bool AreAnyVisible
        {
            get { return (ActivePool != null) ? ActivePool.AreAnyVisible : false; }
        }

        public void ToggleMenu()
        {
            if (AreAnyVisible)
            {
                if (_overwriteMenu.Visible) _saveService.Cancel();
                ClearNodeUndo();
                ActivePool.HideAll();
            }
            else
                MainMenu.Visible = true;
        }

        public void HideAll()
        {
            ClearNodeUndo();
            if (ActivePool != null) ActivePool.HideAll();
        }

        public void ShowMainMenu()
        {
            SavedPathsMenu.Visible = false;
            _randomPathsMenu.Visible = false;
            _nodesMenu.Visible = false;
            _blurMenu.Visible = false;
            FollowOptionsMenu.Visible = false;
            MainMenu.Visible = true;
        }

        private void ReturnToSavedPaths(int selectedIndex)
        {
            foreach (var menu in _pathSubMenus) menu.Visible = false;
            foreach (var menu in _pendingSubMenuRemovals) menu.Visible = false;
            SavedPathsMenu.Visible = true;
            if (SavedPathsMenu.Items.Count > 0)
                SavedPathsMenu.SelectedIndex = Math.Max(0, Math.Min(selectedIndex, SavedPathsMenu.Items.Count - 1));
        }

        public void SyncCameraOptionsWithMenu()
        {
            try
            {
                _speedListItem.SelectedItem = SnapSpeedToNearest(_cameraService.CurrentSpeed);
                SyncFollowOptionsWithMenu();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "MenuService: Error in SyncCameraOptionsWithMenu");
            }
        }

        public void RefreshSavedPathsMenu()
        {
            try
            {
                foreach (var m in _pathSubMenus)
                    _pendingSubMenuRemovals.Add(m);
                _pathSubMenus.Clear();
                _pathParents.Clear();
                _pathIndices.Clear();
                SavedPathsMenu.Clear();

                List<string> allPaths = PathManager.GetAllSavedPaths();
                allPaths.Sort(StringComparer.CurrentCultureIgnoreCase);

                NativeItem searchItem = new NativeItem("~b~Поиск", string.IsNullOrEmpty(_savedPathsSearch) ? "Нажмите, чтобы ввести текст" : "Фильтр: \"" + _savedPathsSearch + "\"");
                searchItem.Activated += delegate
                {
                    try
                    {
                        Function.Call(Hash.DISPLAY_ONSCREEN_KEYBOARD, true, "R*", "", _savedPathsSearch, "", "", "", 64);
                        _keyboardState = KeyboardState.Search;
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Search input error");
                    }
                };
                SavedPathsMenu.Add(searchItem);

                if (!string.IsNullOrEmpty(_savedPathsSearch))
                {
                    NativeItem clearSearch = new NativeItem("~y~Сбросить поиск", "Показать все сохранённые пути");
                    clearSearch.Activated += delegate { _savedPathsSearch = ""; RefreshSavedPathsMenu(); SavedPathsMenu.SelectedIndex = 0; };
                    SavedPathsMenu.Add(clearSearch);
                }

                List<string> filteredPaths;
                if (string.IsNullOrEmpty(_savedPathsSearch))
                    filteredPaths = allPaths;
                else
                    filteredPaths = allPaths.FindAll(p => p.IndexOf(_savedPathsSearch, StringComparison.OrdinalIgnoreCase) >= 0);

                if (allPaths.Count == 0)
                {
                    SavedPathsMenu.Add(new NativeItem("~y~Нет сохранённых путей", "Сначала сохраните путь!"));
                    return;
                }

                if (filteredPaths.Count == 0)
                {
                    SavedPathsMenu.Add(new NativeItem("~r~Совпадений нет", "Нет путей по запросу \"" + _savedPathsSearch + "\""));
                    return;
                }

                foreach (string pathName in filteredPaths)
                {
                    NativeMenu pathSubMenu = new NativeMenu(pathName, "Действия");
                    ActivePool.Add(pathSubMenu);
                    _pathSubMenus.Add(pathSubMenu);
                    _pathParents[pathSubMenu] = SavedPathsMenu;
                    _pathIndices[pathSubMenu] = SavedPathsMenu.Items.Count;
                    string currentPathName = pathName;

                    NativeItem loadBtn = new NativeItem("~g~Загрузить", "Загрузить и воспроизвести");
                    string pn1 = pathName;
                    loadBtn.Activated += delegate
                    {
                        try
                        {
                            _saveService.LoadPath(pn1);
                            ActivePool.HideAll();
                        }
                        catch (Exception ex)
                        {
                            Logger.Error(ex, "Error loading: " + pn1);
                            GTA.UI.Notification.PostTicker("~r~Не удалось загрузить: " + ex.Message, false, false);
                        }
                    };
                    pathSubMenu.Add(loadBtn);

                    NativeItem renameBtn = new NativeItem("~y~Переименовать", "Переименовать этот путь");
                    string renamePn = pathName;
                    renameBtn.Activated += delegate
                    {
                        try
                        {
                            Function.Call(Hash.DISPLAY_ONSCREEN_KEYBOARD, true, "R*", "", "", "", "", "", 64);
                            _keyboardState = KeyboardState.Rename;
                            _renameTargetPath = renamePn;
                        }
                        catch (Exception ex)
                        {
                            Logger.Error(ex, "Error renaming path");
                        }
                    };
                    pathSubMenu.Add(renameBtn);

                    NativeMenu delMenu = new NativeMenu("Удалить: " + pathName, "Вы уверены?");
                    ActivePool.Add(delMenu);
                    _pathSubMenus.Add(delMenu);
                    _pathParents[delMenu] = pathSubMenu;

                    NativeItem delYesBtn = new NativeItem("~r~Да, удалить", "Подтвердить");
                    string pn2 = pathName;
                    delYesBtn.Activated += delegate
                    {
                        try
                        {
                            int selected = _pathIndices.ContainsKey(pathSubMenu) ? _pathIndices[pathSubMenu] : 0;
                            if (_saveService.DeletePath(pn2))
                            {
                                delMenu.Visible = false;
                                pathSubMenu.Visible = false;
                                RefreshSavedPathsMenu();
                                SavedPathsMenu.Visible = true;
                                if (SavedPathsMenu.Items.Count > 0)
                                    SavedPathsMenu.SelectedIndex = Math.Min(selected, SavedPathsMenu.Items.Count - 1);
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Error(ex, "Error deleting: " + pn2);
                            GTA.UI.Notification.PostTicker("~r~Не удалось удалить: " + ex.Message, false, false);
                        }
                    };
                    delMenu.Add(delYesBtn);

                    NativeItem deleteBtn = new NativeItem("~r~Удалить", "Удалить этот путь");
                    deleteBtn.Activated += delegate { pathSubMenu.Visible = false; delMenu.Visible = true; };
                    pathSubMenu.Add(deleteBtn);

                    NativeItem pathItem = new NativeItem(pathName, "Нажмите, чтобы открыть действия");
                    pathItem.Activated += delegate { SavedPathsMenu.Visible = false; pathSubMenu.Visible = true; };
                    SavedPathsMenu.Add(pathItem);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "MenuService: Error in RefreshSavedPathsMenu");
            }
        }

        public bool HandleBackNavigation()
        {
            try
            {
                if (_keyboardState != KeyboardState.None) return true;
                if (_overwriteMenu != null && _overwriteMenu.Visible)
                {
                    _overwriteMenu.Visible = false;
                    _saveService.Cancel();
                    MainMenu.Visible = true;
                    return true;
                }
                if (_resetConfirmMenu != null && _resetConfirmMenu.Visible)
                {
                    _resetConfirmMenu.Visible = false;
                    _nodesMenu.Visible = true;
                    return true;
                }
                foreach (var m in _pathSubMenus)
                {
                    if (m.Visible)
                    {
                        m.Visible = false;
                        NativeMenu parent;
                        if (_pathParents.TryGetValue(m, out parent))
                        {
                            parent.Visible = true;
                            int index;
                            if (parent == SavedPathsMenu && _pathIndices.TryGetValue(m, out index))
                                SavedPathsMenu.SelectedIndex = index;
                        }
                        return true;
                    }
                }

                if (SavedPathsMenu.Visible)
                {
                    SavedPathsMenu.Visible = false;
                    MainMenu.Visible = true;
                    return true;
                }

                foreach (var m in _nodeSubMenus)
                {
                    if (m.Visible)
                    {
                        m.Visible = false;
                        RefreshNodeEditorMenu();
                        NodeEditorMenu.Visible = true;
                        if (_lastSelectedNodeIndex >= 0 && _lastSelectedNodeIndex < NodeEditorMenu.Items.Count)
                            NodeEditorMenu.SelectedIndex = _lastSelectedNodeIndex + (_deletedNode != null ? 1 : 0);
                        return true;
                    }
                }

                if (NodeEditorMenu.Visible)
                {
                    NodeEditorMenu.Visible = false;
                    ClearNodeUndo();
                    _nodesMenu.Visible = true;
                    return true;
                }

                if (_randomPathsMenu.Visible)
                {
                    _randomPathsMenu.Visible = false;
                    MainMenu.Visible = true;
                    return true;
                }

                if (_blurMenu.Visible)
                {
                    _blurMenu.Visible = false;
                    MainMenu.Visible = true;
                    return true;
                }

                if (_nodesMenu.Visible)
                {
                    _nodesMenu.Visible = false;
                    MainMenu.Visible = true;
                    return true;
                }

                if (FollowOptionsMenu.Visible)
                {
                    FollowOptionsMenu.Visible = false;
                    return true;
                }

                if (_cameraService.IsSelectorActive)
                {
                    _cameraService.CancelPointSelector();
                    return true;
                }

                if (MainMenu.Visible) { MainMenu.Visible = false; return true; }
                return false;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "MenuService: Error in HandleBackNavigation");
                return false;
            }
        }

        public int GetNodeDuration() { return _cameraService.NodeDuration; }

        public void IncreaseNodeDuration()
        {
            _cameraService.NodeDuration += 250;
        }

        public void DecreaseNodeDuration()
        {
            _cameraService.NodeDuration = Math.Max(250, _cameraService.NodeDuration - 250);
        }

        public void Dispose()
        {
            if (ActivePool != null)
            {
                ActivePool.HideAll();
                ActivePool = null;
            }
        }

        private void RefreshRandomPathsMenu()
        {
            _randomPathsMenu.Clear();
            List<string> names = PathManager.GetAllSavedPaths();
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            _randomSelection.RemoveWhere(name => !names.Exists(saved => string.Equals(saved, name, StringComparison.OrdinalIgnoreCase)));

            NativeItem launch = new NativeItem("~p~Запустить рандом", "Новая комбинация при каждом запуске");
            launch.Activated += delegate
            {
                if (_randomSelection.Count < 2 || _randomSelection.Count > 10)
                {
                    GTA.UI.Notification.PostTicker("~y~Выберите от 2 до 10 путей.", false, false);
                    return;
                }
                try
                {
                    List<CameraPath> sources = new List<CameraPath>();
                    foreach (string name in names)
                    {
                        if (!_randomSelection.Contains(name)) continue;
                        CameraPath path = PathManager.LoadPath(name);
                        if (path == null) throw new InvalidOperationException("Не удалось прочитать путь: " + name);
                        sources.Add(path);
                    }
                    CameraPath mixed = CameraPath.Mix(sources, _random);
                    if (!_cameraService.LoadPath(mixed))
                    {
                        GTA.UI.Notification.PostTicker("~r~Не удалось применить случайный путь.", false, false);
                        return;
                    }
                    _saveService.ForgetCurrentPath();
                    if (_cameraService.StartPlayback()) ActivePool.HideAll();
                }
                catch (ArgumentException)
                {
                    GTA.UI.Notification.PostTicker("~r~У выбранных путей должно быть одинаковое число узлов (минимум 2).", false, false);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "MenuService: Random path failed");
                    GTA.UI.Notification.PostTicker("~r~Не удалось собрать случайный путь: " + ex.Message, false, false);
                }
            };
            _randomPathsMenu.Add(launch);

            NativeItem search = new NativeItem("~b~Поиск", string.IsNullOrEmpty(_randomPathsSearch) ? "Нажмите, чтобы ввести текст" : "Фильтр: \"" + _randomPathsSearch + "\"");
            search.Activated += delegate
            {
                Function.Call(Hash.DISPLAY_ONSCREEN_KEYBOARD, true, "R*", "", _randomPathsSearch, "", "", "", 64);
                _keyboardState = KeyboardState.RandomSearch;
            };
            _randomPathsMenu.Add(search);
            if (!string.IsNullOrEmpty(_randomPathsSearch))
            {
                NativeItem clearSearch = new NativeItem("~y~Сбросить поиск", "Показать все сохранённые пути");
                clearSearch.Activated += delegate
                {
                    _randomPathsSearch = "";
                    RefreshRandomPathsMenu();
                    _randomPathsMenu.SelectedIndex = 1;
                };
                _randomPathsMenu.Add(clearSearch);
            }

            if (names.Count == 0)
                _randomPathsMenu.Add(new NativeItem("~y~Нет сохранённых путей"));
            int visibleCount = 0;
            foreach (string name in names)
            {
                if (!string.IsNullOrEmpty(_randomPathsSearch) && name.IndexOf(_randomPathsSearch, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                visibleCount++;
                string pathName = name;
                CameraPath path = PathManager.LoadPath(pathName);
                NativeItem item = new NativeItem("", "Нажмите, чтобы выбрать или убрать путь");
                item.AltTitle = path != null && path.Positions != null ? path.Positions.Count + " узл." : "? узл.";
                Action updateTitle = delegate { item.Title = (_randomSelection.Contains(pathName) ? "~g~☑~s~ " : "☐ ") + pathName; };
                updateTitle();
                item.Activated += delegate
                {
                    if (!_randomSelection.Contains(pathName))
                    {
                        if (_randomSelection.Count >= 10)
                        {
                            GTA.UI.Notification.PostTicker("~y~Можно выбрать не больше 10 путей.", false, false);
                            return;
                        }
                        _randomSelection.Add(pathName);
                    }
                    else _randomSelection.Remove(pathName);
                    updateTitle();
                };
                _randomPathsMenu.Add(item);
            }
            if (names.Count > 0 && visibleCount == 0)
                _randomPathsMenu.Add(new NativeItem("~y~Совпадений нет", "Измените или сбросьте запрос"));
        }

        private void CreateMainMenu()
        {
            MainMenu = new NativeMenu(ModPack.Core.ModuleMenus.Camera.Title, "Пролётки");

            _startItem = new NativeItem("Воспроизвести путь", "Предпросмотр пролётки с выбранной скоростью.");
            _startItem.Activated += (s, e) =>
            {
                if (_cameraService.IsPlaybackRunning) _cameraService.StopPlayback();
                else
                {
                    ActivePool.HideAll();
                    _cameraService.StartPlayback();
                }
            };
            MainMenu.Add(_startItem);

            var render = new NativeItem("~g~Отрендерить пролётку",
                "Сохранить весь путь со звуком в Видео / GTA V / Camera. Скорость ×1. Оставь GTA активной. Backspace — прервать.");
            render.AltTitle = "~g~MP4 · 60 FPS";
            render.Activated += delegate
            {
                if (_cameraService.StartRender()) ActivePool.HideAll();
            };
            MainMenu.Add(render);

            NativeItem randomItem = new NativeItem("~p~Случайная пролётка", "Выбрать пути и собрать новую комбинацию");
            randomItem.Activated += delegate
            {
                RefreshRandomPathsMenu();
                MainMenu.Visible = false;
                _randomPathsMenu.Visible = true;
            };
            MainMenu.Add(randomItem);

            NativeItem nodesItem = new NativeItem("~b~Узлы", "Расставить, изменить или сбросить узлы");
            nodesItem.Activated += (s, e) => { MainMenu.Visible = false; _nodesMenu.Visible = true; };
            MainMenu.Add(nodesItem);

            _setupNodesItem = new NativeItem("~g~Расставить узлы", "Создать новые точки камеры");
            _setupNodesItem.Activated += (s, e) =>
            {
                ActivePool.HideAll();
                _cameraService.EnterPointSelector();
            };
            _nodesMenu.Add(_setupNodesItem);

            _editNodesItem = new NativeItem("~b~Редактировать узлы", "Изменить существующие точки камеры");
            _editNodesItem.Activated += (s, e) =>
            {
                _lastSelectedNodeIndex = -1;
                RefreshNodeEditorMenu();
                _nodesMenu.Visible = false;
                NodeEditorMenu.Visible = true;
            };
            _nodesMenu.Add(_editNodesItem);

            _savePathItem = new NativeItem("Сохранить текущий путь", "Сохранить узлы и настройки пути для дальнейшего редактирования.");
            _savePathItem.Activated += (s, e) =>
            {
                ActivePool.HideAll();
                _saveService.StartSave();
            };
            MainMenu.Add(_savePathItem);

            _loadPathItem = new NativeItem("Загрузить путь", "Загрузить, переименовать или удалить сохранённый путь");
            _loadPathItem.Activated += (s, e) => { MainMenu.Visible = false; SavedPathsMenu.Visible = true; };
            MainMenu.Add(_loadPathItem);

            _resetItem = new NativeItem("~r~Сбросить узлы", "Удалить узлы текущего пути; сохранённые пути останутся");
            _resetItem.Activated += (s, e) => { _nodesMenu.Visible = false; _resetConfirmMenu.Visible = true; };
            _nodesMenu.Add(_resetItem);

            _speedListItem = new NativeListItem<string>("Скорость", "Множитель скорости воспроизведения");
            foreach (string speed in Utils.SpeedLabels)
                _speedListItem.Items.Add(speed);
            _speedListItem.SelectedItem = "x1.00";
            _speedListItem.ItemChanged += OnSpeedChanged;
            MainMenu.Add(_speedListItem);

            NativeItem blurItem = new NativeItem("~b~Размытие", "Глубина резкости и настройки фокуса");
            blurItem.Activated += delegate { MainMenu.Visible = false; _blurMenu.Visible = true; };
            MainMenu.Add(blurItem);
        }

        private void CreateBlurMenu()
        {
            _blurMenu = new NativeMenu("Размытие", "Настройки глубины резкости");
            _depthOfFieldCheckbox = new NativeCheckboxItem("Глубина резкости",
                "Фокус на объекте в центре кадра во время пролётки", _cameraService.DepthOfFieldEnabled);
            _depthOfFieldCheckbox.CheckboxChanged += (s, e) =>
                _cameraService.DepthOfFieldEnabled = _depthOfFieldCheckbox.Checked;
            _blurMenu.Add(_depthOfFieldCheckbox);

            _blurStrengthSlider = new NativeSliderItem("Сила размытия",
                "0 — нет размытия, 100 — максимальная сила", 100, _cameraService.DofStrength);
            _focusWidthSlider = new NativeSliderItem("Ширина зоны резкости",
                "Процент расстояния до объекта; больше — шире резкая зона", 50, _cameraService.DofWidth);
            _focusSpeedSlider = new NativeSliderItem("Скорость фокуса",
                "0 — плавно, 100 — быстро переводит резкость", 100, _cameraService.DofFocusSpeed);
            _focusDistanceSlider = new NativeSliderItem("Дальность луча (м)",
                "Как далеко искать объект в центре кадра", 500, _cameraService.DofMaxDistance);
            _focusOffsetSlider = new NativeSliderItem("Смещение фокуса",
                "50 — точно на объекте; меньше — ближе, больше — дальше (до 5 м)",
                100, _cameraService.DofOffset);
            _blurForegroundCheckbox = new NativeCheckboxItem("Размывать передний план",
                "Размывать объекты перед точкой фокуса", _cameraService.DofBlurForeground);

            _blurStrengthSlider.ValueChanged += (s, e) => SaveBlurSettings();
            _focusWidthSlider.ValueChanged += (s, e) => SaveBlurSettings();
            _focusSpeedSlider.ValueChanged += (s, e) => SaveBlurSettings();
            _focusDistanceSlider.ValueChanged += (s, e) => SaveBlurSettings();
            _focusOffsetSlider.ValueChanged += (s, e) => SaveBlurSettings();
            _blurForegroundCheckbox.CheckboxChanged += (s, e) => SaveBlurSettings();
            _blurMenu.Add(_blurStrengthSlider);
            _blurMenu.Add(_focusWidthSlider);
            _blurMenu.Add(_focusSpeedSlider);
            _blurMenu.Add(_focusDistanceSlider);
            _blurMenu.Add(_focusOffsetSlider);
            _blurMenu.Add(_blurForegroundCheckbox);
        }

        private void SaveBlurSettings()
        {
            if (_focusWidthSlider.Value < 1) _focusWidthSlider.Value = 1;
            if (_focusDistanceSlider.Value < 10) _focusDistanceSlider.Value = 10;
            _cameraService.ConfigureDepthOfField(_blurStrengthSlider.Value, _focusWidthSlider.Value,
                _focusSpeedSlider.Value, _focusDistanceSlider.Value, _focusOffsetSlider.Value,
                _blurForegroundCheckbox.Checked);
        }

        private void CreateConfirmationMenus()
        {
            _resetConfirmMenu = new NativeMenu("Сброс узлов", "Удалить узлы текущего пути?");
            NativeItem resetYes = new NativeItem("~r~Да, сбросить");
            resetYes.Activated += delegate
            {
                _cameraService.ResetAll();
                _saveService.ForgetCurrentPath();
                ClearNodeUndo();
                _resetConfirmMenu.Visible = false;
                _nodesMenu.Visible = true;
            };
            _resetConfirmMenu.Add(resetYes);
            NativeItem resetNo = new NativeItem("Отмена");
            resetNo.Activated += delegate { _resetConfirmMenu.Visible = false; _nodesMenu.Visible = true; };
            _resetConfirmMenu.Add(resetNo);

            _overwriteMenu = new NativeMenu("Сохранение пути", "Имя уже существует");
            _overwriteItem = new NativeItem("~r~Перезаписать");
            _overwriteItem.Activated += delegate
            {
                _overwriteMenu.Visible = false;
                _saveService.ConfirmOverwrite();
                MainMenu.Visible = true;
            };
            _overwriteMenu.Add(_overwriteItem);
            NativeItem differentName = new NativeItem("Другое имя");
            differentName.Activated += delegate { _overwriteMenu.Visible = false; _saveService.ChooseDifferentName(); };
            _overwriteMenu.Add(differentName);
            NativeItem cancel = new NativeItem("Отмена");
            cancel.Activated += delegate { _overwriteMenu.Visible = false; _saveService.Cancel(); MainMenu.Visible = true; };
            _overwriteMenu.Add(cancel);
        }

        private void CreateFollowOptionsMenu()
        {
            FollowOptionsMenu = new NativeMenu("Настройки следования", "");

            _followCameraCheckbox = new NativeCheckboxItem("Следование камеры",
                "Кинематографичная камера за персонажем после удара", false);
            _followCameraCheckbox.CheckboxChanged += (s, e) =>
                _followCameraService.Enabled = _followCameraCheckbox.Checked;
            FollowOptionsMenu.Add(_followCameraCheckbox);
            FollowOptionsMenu.Shown += (s, e) => SyncFollowOptionsWithMenu();

            _followDurationListItem = new NativeListItem<string>("Макс. длительность", "Аварийный лимит следования, если цель долго не останавливается");
            for (int i = 0; i < FollowDurationLabels.Length; i++)
                _followDurationListItem.Items.Add(FollowDurationLabels[i]);
            _followDurationListItem.SelectedItem = "7 с";
            FollowOptionsMenu.Add(_followDurationListItem);

            _followGravityListItem = new NativeListItem<string>("Гравитация", "Насколько легко цель летит во время следования");
            for (int i = 0; i < FollowGravityLabels.Length; i++)
                _followGravityListItem.Items.Add(FollowGravityLabels[i]);
            _followGravityListItem.SelectedItem = "Очень лёгкая";
            FollowOptionsMenu.Add(_followGravityListItem);

            _followHitForceListItem = new NativeListItem<string>("Сила удара", "Множитель горизонтального отлёта цели");
            for (int i = 0; i < FollowHitForceLabels.Length; i++)
                _followHitForceListItem.Items.Add(FollowHitForceLabels[i]);
            _followHitForceListItem.SelectedItem = "x1.00";
            FollowOptionsMenu.Add(_followHitForceListItem);

            _followDurationListItem.ItemChanged += OnFollowDurationChanged;
            _followGravityListItem.ItemChanged += OnFollowGravityChanged;
            _followHitForceListItem.ItemChanged += OnFollowHitForceChanged;
        }

        private void CreateSavedPathsMenu()
        {
            SavedPathsMenu = new NativeMenu("Сохранённые пути", "");
        }

        private void CreateNodeEditorMenu()
        {
            NodeEditorMenu = new NativeMenu("Редактор узлов", "Выберите узел");
        }

        private NativeListItem<string> CreateStopPercent(int index, bool entry)
        {
            var item = new NativeListItem<string>(entry ? "Вход · торможение" : "Выход · разгон",
                entry ? "Доля времени перехода от предыдущего узла. 0% — без торможения."
                      : "Доля времени перехода к следующему узлу. 0% — без разгона.");
            for (int i = 0; i <= 100; ++i) item.Items.Add(i + "%");
            var timing = _cameraService.SplineCamera.GetStopTiming(index);
            item.SelectedIndex = entry ? timing.EntryPercent : timing.ExitPercent;
            item.ItemChanged += delegate(object sender, ItemChangedEventArgs<string> args)
            {
                var spline = _cameraService.SplineCamera;
                int percent = item.Items.IndexOf(args.Object);
                if (percent < 0 || spline == null || index >= spline.Nodes.Count) return;
                var current = spline.GetStopTiming(index);
                if (entry) current.EntryPercent = percent;
                else current.ExitPercent = percent;
                spline.SetStopTiming(index, current);
                ClearNodeUndo();
                if (!_cameraService.IsSplineCamActive) return;
                // Preview the approach for braking, and the departure for acceleration.
                spline.SetStartNodeIndex(entry ? Math.Max(0, index - 1) : index);
                spline.RestartInterpolator();
            };
            return item;
        }

        private void AddNodeMode(NativeMenu menu, int index, int mode)
        {
            var item = new NativeListItem<string>("Интерполяция",
                "В режиме «Стоп линейно» можно отдельно настроить торможение и разгон.");
            item.Items.AddRange(NodeModeNames);
            item.SelectedIndex = mode;
            menu.Add(item);

            NativeListItem<string> entry = null, exit = null;
            Action<bool> showControls = delegate(bool show)
            {
                if (show && entry == null)
                {
                    entry = CreateStopPercent(index, true);
                    exit = CreateStopPercent(index, false);
                    int at = menu.Items.IndexOf(item) + 1;
                    menu.Add(at, entry);
                    menu.Add(at + 1, exit);
                }
                else if (!show && entry != null)
                {
                    menu.Remove(exit);
                    menu.Remove(entry);
                    entry = exit = null;
                }
            };
            showControls(mode == (int)NodeInterpMode.LinearStop);
            item.ItemChanged += delegate(object sender, ItemChangedEventArgs<string> args)
            {
                int next = Array.IndexOf(NodeModeNames, args.Object);
                var spline = _cameraService.SplineCamera;
                if (next < 0 || spline == null || index >= spline.Nodes.Count) return;
                spline.SetNodeInterpolationMode(index, next);
                _updateStopControls = delegate { showControls(next == (int)NodeInterpMode.LinearStop); };
                ClearNodeUndo();
                spline.SetStartNodeIndex(index);
                _cameraService.RestartPlaybackIfActive();
            };
        }

        public void RefreshNodeEditorMenu()
        {
            try
            {
                foreach (var m in _nodeSubMenus)
                    _pendingSubMenuRemovals.Add(m);
                _nodeSubMenus.Clear();
                NodeEditorMenu.Clear();

                var spline = _cameraService.SplineCamera;
                if (spline == null || spline.Nodes.Count == 0)
                {
                    NodeEditorMenu.Add(new NativeItem("~y~Нет узлов", "Сначала расставьте узлы"));
                    return;
                }
                int nodeCount = spline.Nodes.Count;

                if (_deletedNode != null)
                {
                    NativeItem undo = new NativeItem("~g~Отменить удаление", "Восстановить удалённый узел");
                    undo.Activated += delegate
                    {
                        if (spline.RestoreNode(_deletedNodeIndex, _deletedNode))
                        {
                            _lastSelectedNodeIndex = _deletedNodeIndex;
                            ClearNodeUndo();
                            _cameraService.RestartPlaybackIfActive();
                            RefreshNodeEditorMenu();
                        }
                    };
                    NodeEditorMenu.Add(undo);
                }

                var nodeModes = spline.GetNodeInterpolationModes();
                float totalSec = 0f;
                for (int i = 0; i < nodeCount; i++)
                {
                    try
                    {
                        int nodeIndex = i;
                        Vector3 pos = spline.Nodes[i].Item1;
                        int duration = spline.GetDurations()[i];
                        int nodeMode = i < nodeModes.Count ? CameraInterpolator.NormalizeMode(nodeModes[i]) : 0;

                        string modeLabel = NodeModeNames[nodeMode];
                        float durSec = (float)duration / 1000f;
                        totalSec += durSec;
                        string label = "Узел " + (i + 1) + " · " + durSec.ToString("F2") + "с · " + modeLabel;
                        string desc = "Поз: " + pos.X.ToString("F1") + ", " + pos.Y.ToString("F1") + ", " + pos.Z.ToString("F1");

                        NativeMenu nodeMenu = new NativeMenu("Узел " + (i + 1), "Длительность и интерполяция");
                        ActivePool.Add(nodeMenu);
                        _nodeSubMenus.Add(nodeMenu);

                        // Duration list item: 0.00..30.00 in 0.25s steps
                        NativeListItem<string> durItem = new NativeListItem<string>("Длительность", "Длительность узла в секундах");
                        for (int d = 0; d <= 30000; d += 250)
                            durItem.Items.Add(((float)d / 1000f).ToString("F2"));
                        string foundDur = durSec.ToString("F2");
                        if (durItem.Items.Contains(foundDur))
                            durItem.SelectedItem = foundDur;
                        int capturedIndex = nodeIndex;
                        durItem.ItemChanged += delegate(object sender, ItemChangedEventArgs<string> args)
                        {
                            float newDurSec;
                            if (float.TryParse(args.Object, out newDurSec) && newDurSec >= 0f)
                            {
                                int newDurMs = (int)(newDurSec * 1000f);
                                var sp = _cameraService.SplineCamera;
                                if (sp != null)
                                {
                                    sp.SetNodeDuration(capturedIndex, newDurMs);
                                    ClearNodeUndo();
                                    sp.SetStartNodeIndex(capturedIndex);
                                    _cameraService.RestartPlaybackIfActive();
                                }
                            }
                        };
                        nodeMenu.Add(durItem);

                        AddNodeMode(nodeMenu, nodeIndex, nodeMode);

                        // Node color
                        int curArgb = _cameraService.SplineCamera.GetNodeColor(nodeIndex);
                        NativeListItem<string> colorItem = new NativeListItem<string>("Цвет", "Цвет маркера узла для ориентации при редактировании");
                        for (int ci = 0; ci < NodeColorNames.Length; ci++)
                            colorItem.Items.Add(NodeColorNames[ci]);
                        string foundColor = "Белый";
                        for (int ci = 0; ci < NodeColorValues.Length; ci++)
                        {
                            if (NodeColorValues[ci].ToArgb() == curArgb)
                            {
                                foundColor = NodeColorNames[ci];
                                break;
                            }
                        }
                        colorItem.SelectedItem = foundColor;
                        int capturedColorIndex = nodeIndex;
                        colorItem.ItemChanged += delegate(object sender, ItemChangedEventArgs<string> args)
                        {
                            int newArgb = Color.White.ToArgb();
                            for (int ci = 0; ci < NodeColorNames.Length; ci++)
                            {
                                if (NodeColorNames[ci] == args.Object)
                                {
                                    newArgb = NodeColorValues[ci].ToArgb();
                                    break;
                                }
                            }
                            var sp = _cameraService.SplineCamera;
                            if (sp != null)
                            {
                                sp.SetNodeColor(capturedColorIndex, newArgb);
                                ClearNodeUndo();
                            }
                        };
                        nodeMenu.Add(colorItem);

                        // Per-node FOV
                        int curFov = _cameraService.SplineCamera.GetNodeFov(nodeIndex);
                        NativeListItem<string> fovItem = new NativeListItem<string>("Поле зрения (FOV)", "Индивидуальное поле зрения узла");
                        for (int f = 1; f <= 130; f++)
                            fovItem.Items.Add(f.ToString());
                        string foundFov = curFov.ToString();
                        if (fovItem.Items.Contains(foundFov))
                            fovItem.SelectedItem = foundFov;
                        int capturedFovIndex = nodeIndex;
                        fovItem.ItemChanged += delegate(object sender, ItemChangedEventArgs<string> args)
                        {
                            int newFov;
                            if (int.TryParse(args.Object, out newFov) && newFov > 0)
                            {
                                var sp = _cameraService.SplineCamera;
                                if (sp != null)
                                {
                                    sp.SetNodeFov(capturedFovIndex, newFov);
                                    ClearNodeUndo();
                                    _cameraService.PreviewNodeFov(capturedFovIndex);
                                }
                            }
                        };
                        nodeMenu.Add(fovItem);

                        // Edit camera of the node
                        NativeItem editCamItem = new NativeItem("~y~Изменить камеру узла", "Свободная камера в позиции узла. Поменяйте ракурс/позицию, ЛКМ — применить и вернуться");
                        editCamItem.Tag = EditCameraTag;
                        int editCamIndex = nodeIndex;
                        editCamItem.Activated += delegate
                        {
                            ClearNodeUndo();
                            nodeMenu.Visible = false;
                            NodeEditorMenu.Visible = false;
                            _cameraService.EnterPointSelectorForNode(editCamIndex);
                        };
                        nodeMenu.Add(editCamItem);

                        // Duplicate node
                        NativeItem dupItem = new NativeItem("~g~Дублировать узел", "Вставить копию этого узла сразу после него");
                        int dupIndex = nodeIndex;
                        dupItem.Activated += delegate
                        {
                            var sp = _cameraService.SplineCamera;
                            if (sp != null && sp.DuplicateNode(dupIndex))
                            {
                                ClearNodeUndo();
                                _lastSelectedNodeIndex = dupIndex + 1;
                                _cameraService.RestartPlaybackIfActive();
                                nodeMenu.Visible = false;
                                RefreshNodeEditorMenu();
                                NodeEditorMenu.Visible = true;
                            }
                        };
                        nodeMenu.Add(dupItem);

                        // Delete node
                        NativeItem delItem = new NativeItem("~r~Удалить узел", "Удалить этот узел (должно остаться минимум 2)");
                        int delIndex = nodeIndex;
                        delItem.Activated += delegate
                        {
                            var sp = _cameraService.SplineCamera;
                            if (sp != null)
                            {
                                var snapshot = sp.CaptureNode(delIndex);
                                if (sp.RemoveNode(delIndex))
                                {
                                    _deletedNode = snapshot;
                                    _deletedNodeIndex = delIndex;
                                    _undoNodeCount = sp.Nodes.Count;
                                    _lastSelectedNodeIndex = Math.Min(delIndex, sp.Nodes.Count - 1);
                                    sp.CancelFovPreview();
                                    _cameraService.RestartPlaybackIfActive();
                                    nodeMenu.Visible = false;
                                    RefreshNodeEditorMenu();
                                    NodeEditorMenu.Visible = true;
                                }
                                else
                                {
                                    GTA.UI.Notification.PostTicker("~r~Нужно минимум 2 узла!", false, false);
                                }
                            }
                        };
                        nodeMenu.Add(delItem);

                        NativeItem nodeItem = new NativeItem(label, desc);
                        nodeItem.AltTitle = totalSec.ToString("F2") + "с";
                        if (curArgb != Color.White.ToArgb())
                        {
                            Color nodeTextColor = Color.FromArgb(curArgb);
                            nodeItem.Colors.TitleNormal = nodeTextColor;
                            nodeItem.Colors.TitleHovered = nodeTextColor;
                        }
                        int capturedNodeIndex = nodeIndex;
                        nodeItem.Activated += delegate { _lastSelectedNodeIndex = capturedNodeIndex; NodeEditorMenu.Visible = false; nodeMenu.Visible = true; };
                        NodeEditorMenu.Add(nodeItem);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "MenuService: Error creating node item " + i);
                        NodeEditorMenu.Add(new NativeItem("~r~Узел " + (i + 1) + " (ошибка)", ex.Message));
                    }
                }
                int restoreIdx = _lastSelectedNodeIndex + (_deletedNode != null ? 1 : 0);
                if (_lastSelectedNodeIndex >= 0 && restoreIdx < NodeEditorMenu.Items.Count)
                    NodeEditorMenu.SelectedIndex = restoreIdx;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "MenuService: Error in RefreshNodeEditorMenu");
            }
        }

        private void OnSpeedChanged(object sender, ItemChangedEventArgs<string> e)
        {
            string sel = e.Object;
            if (sel != null && sel.StartsWith("x"))
            {
                float v;
                if (float.TryParse(sel.Substring(1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 0f)
                {
                    _cameraService.CurrentSpeed = v;
                    var sc = _cameraService.SplineCamera;
                    if (sc != null && sc.Nodes.Count >= 2)
                    {
                        sc.Speed = v;
                        sc.RestartInterpolator();
                    }
                    Logger.Info("MenuService: Speed changed to x" + v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                }
            }
        }

        private void OnFollowDurationChanged(object sender, ItemChangedEventArgs<string> e)
        {
            int index = _followDurationListItem.SelectedIndex;
            if (index < 0 || index >= FollowDurationValues.Length)
                index = 2;

            _followCameraService.FollowDurationMs = FollowDurationValues[index];
            Logger.Info("MenuService: Follow max duration changed to " + _followCameraService.FollowDurationMs + " ms");
        }

        private void OnFollowGravityChanged(object sender, ItemChangedEventArgs<string> e)
        {
            int index = _followGravityListItem.SelectedIndex;
            if (index < 0 || index >= FollowGravityValues.Length)
                index = 2;

            _followCameraService.GravityLevel = FollowGravityValues[index];
            Logger.Info("MenuService: Follow gravity changed to level " + _followCameraService.GravityLevel);
        }

        private void OnFollowHitForceChanged(object sender, ItemChangedEventArgs<string> e)
        {
            int index = _followHitForceListItem.SelectedIndex;
            if (index < 0 || index >= FollowHitForceValues.Length)
                index = 3;

            _followCameraService.HitForceMultiplier = FollowHitForceValues[index];
            Logger.Info("MenuService: Follow hit force changed to x" + _followCameraService.HitForceMultiplier.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        }

        private void SyncFollowOptionsWithMenu()
        {
            if (_followDurationListItem != null)
                _followDurationListItem.SelectedIndex = FindNearestDurationIndex(_followCameraService.FollowDurationMs);
            if (_followGravityListItem != null)
                _followGravityListItem.SelectedIndex = FindGravityIndex(_followCameraService.GravityLevel);
            if (_followHitForceListItem != null)
                _followHitForceListItem.SelectedIndex = FindNearestHitForceIndex(_followCameraService.HitForceMultiplier);
        }

        private static string SnapSpeedToNearest(float speed)
        {
            float nearest = Utils.ValidSpeeds[0];
            float minDiff = Math.Abs(speed - nearest);
            for (int i = 1; i < Utils.ValidSpeeds.Length; i++)
            {
                float diff = Math.Abs(speed - Utils.ValidSpeeds[i]);
                if (diff < minDiff)
                {
                    minDiff = diff;
                    nearest = Utils.ValidSpeeds[i];
                }
            }
            return "x" + nearest.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static int FindNearestDurationIndex(int durationMs)
        {
            int best = 0;
            int bestDiff = Math.Abs(durationMs - FollowDurationValues[0]);
            for (int i = 1; i < FollowDurationValues.Length; i++)
            {
                int diff = Math.Abs(durationMs - FollowDurationValues[i]);
                if (diff < bestDiff)
                {
                    best = i;
                    bestDiff = diff;
                }
            }
            return best;
        }

        private static int FindGravityIndex(int gravityLevel)
        {
            for (int i = 0; i < FollowGravityValues.Length; i++)
            {
                if (FollowGravityValues[i] == gravityLevel)
                    return i;
            }
            return 2;
        }

        private static int FindNearestHitForceIndex(float value)
        {
            int best = 0;
            float bestDiff = Math.Abs(value - FollowHitForceValues[0]);
            for (int i = 1; i < FollowHitForceValues.Length; i++)
            {
                float diff = Math.Abs(value - FollowHitForceValues[i]);
                if (diff < bestDiff)
                {
                    best = i;
                    bestDiff = diff;
                }
            }
            return best;
        }
    }
}
