using System;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using ModPack.Camera.Services;

namespace ModPack.Camera
{
    public class CameraPlugin : IGtaPlugin
    {
        private CameraService _cameraService;
        private SaveService _saveService;
        private InputService _inputService;
        private MenuService _menuService;
        private FollowCameraService _followCameraService;

        private string _durationDisplayText = null;
        private int _durationDisplayUntilMs = 0;

        public void OnStart()
        {
            try
            {
                Logger.Info("=== ModdedCamera Mod Starting ===");

                _cameraService = new CameraService();
                _saveService = new SaveService(_cameraService);
                _inputService = new InputService();
                _followCameraService = new FollowCameraService();
                _menuService = new MenuService(_cameraService, _saveService, _inputService, _followCameraService);

                WireInputEvents();
                WireServiceEvents();

                _cameraService.Initialize();
                _menuService.Initialize();
                _menuService.SyncCameraOptionsWithMenu();
                ModPack.Core.MenuRegistry.Register("CameraFollow", _menuService.FollowOptionsMenu);

                Logger.Info("=== ModdedCamera Mod Started Successfully ===");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CRITICAL: Error during mod initialization");
                GTA.UI.Notification.PostTicker("~r~Ошибка запуска камеры. Подробности в журнале.", false, false);
            }
        }

        private void WireInputEvents()
        {
            _inputService.OnToggleMenu += _menuService.ToggleMenu;
            _inputService.OnBackNavigation += OnBackNavigation;
            _inputService.OnAddNode += OnAddNode;
            _inputService.OnExitPointSelector += delegate { _cameraService.CancelPointSelector(); };
            _inputService.OnScrollDurationUp += OnScrollDurationUp;
            _inputService.OnScrollDurationDown += OnScrollDurationDown;
        }

        private void WireServiceEvents()
        {
            _saveService.OnPathSaved += delegate(string pathName) { _menuService.RefreshSavedPathsMenu(); };
            _saveService.OnPathDeleted += delegate(string pathName) { _menuService.RefreshSavedPathsMenu(); };
            _saveService.OnPathLoaded += delegate(string pathName) { _menuService.SyncCameraOptionsWithMenu(); };
        }

        public void OnTick()
        {
            try
            {
                DrawDurationDisplay();

                bool playerOk = Game.Player != null && Game.Player.Character != null && Game.Player.Character.Exists();
                // Don't drop the camera update (and its fade machine) just because the
                // player entity is briefly missing (loading/transition) while a camera is active.
                if (!playerOk && !_cameraService.HasControl && !_cameraService.IsAnyCameraActive && (_followCameraService == null || !_followCameraService.IsActive)) return;

                bool followBlocked = _cameraService.HasControl || _cameraService.IsAnyCameraActive || (_menuService != null && _menuService.AreAnyVisible);
                if (_followCameraService != null)
                    _followCameraService.Update(followBlocked);

                if (_followCameraService != null && _followCameraService.IsActive)
                {
                    _menuService.Process();
                    return;
                }

                _saveService.Update();
                if (_saveService.State != SaveService.SaveState.None)
                {
                    _menuService.Process();
                    return;
                }

                bool pointSelectorActive = _cameraService.IsSelectorActive;
                bool menusVisible = _menuService.AreAnyVisible;

                if (pointSelectorActive && !menusVisible)
                {
                    _inputService.ProcessPointSelectorInput();
                }

                bool modActive = _cameraService.IsAnyCameraActive || menusVisible;
                if (modActive)
                {
                    if (_cameraService.IsAnyCameraActive)
                        _inputService.DisableWeaponControls();
                    _inputService.DisableInterferingControls();
                }

                _menuService.Process();
                _cameraService.Update();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error in OnTick");
                if (_cameraService != null && _cameraService.IsRenderingVideo) _cameraService.CancelRender();
            }
        }

       public void OnKeyDown(Keys key)
       {
            if (ModPack.Core.MenuTextInput.Active) return;
            try
            {
                if (_cameraService != null && _cameraService.IsRenderingVideo)
                {
                    if (key == Keys.Back) _cameraService.CancelRender();
                    return;
                }
                if (key == Keys.K)
                {
                    _inputService.ProcessKeyUp(key);
                    return;
                }

                if (key == Keys.Back)
                {
                    _inputService.ProcessKeyDown(key);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error in OnKeyDown");
            }
        }

        public void OnAbort()
        {
            try
            {
                Logger.Info("Disposing ModdedCamera...");
                if (_followCameraService != null) _followCameraService.Dispose();
                if (_menuService != null) ModPack.Core.MenuRegistry.Unregister("CameraFollow", _menuService.FollowOptionsMenu);
                if (_cameraService != null) _cameraService.Dispose();
                if (_menuService != null) _menuService.Dispose();
                Logger.Info("ModdedCamera disposed successfully.");
                Logger.Flush();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error during Dispose");
            }
        }

        private void OnBackNavigation()
        {
            Logger.Info("OnBackNavigation called");
            _menuService.HandleBackNavigation();
        }

        private void OnAddNode()
        {
            _cameraService.AddNodeAtCurrentPosition();
        }

        private void OnScrollDurationUp()
        {
            _menuService.IncreaseNodeDuration();
            ShowDurationNotification();
        }

        private void OnScrollDurationDown()
        {
            _menuService.DecreaseNodeDuration();
            ShowDurationNotification();
        }

        private void ShowDurationNotification()
        {
            int durationMs = _menuService.GetNodeDuration();
            _durationDisplayText = "Длительность узла: " + ((float)durationMs / 1000f).ToString("F2") + " с";
            _durationDisplayUntilMs = Game.GameTime + 1500;
        }

        private void DrawDurationDisplay()
        {
            if (_durationDisplayText == null || Game.GameTime > _durationDisplayUntilMs) return;
            try
            {
                float sw = (float)GTA.UI.Screen.Width;
                var t = new GTA.UI.TextElement(
                    _durationDisplayText,
                    new System.Drawing.PointF(sw / 2f, 28f),
                    0.55f);
                t.Alignment = GTA.UI.Alignment.Center;
                t.Outline = true;
                t.Color = System.Drawing.Color.White;
                t.Draw();
            }
            catch (Exception ex)
            {
                Logger.Debug("DrawDurationDisplay warning: " + ex.Message);
            }
        }
    }
}
