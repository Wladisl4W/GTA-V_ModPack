using System;
using System.Collections.Generic;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using ModPack.Core;
using Screen = GTA.UI.Screen;

namespace ModPack.Prefabs
{
public sealed partial class PrefabsPlugin
{
    private sealed class BallPortal
    {
        public readonly Vector3 Center, Normal;
        public readonly float Radius;
        public bool Stream, Loaded;
        public BallPortal(PrefabPlacement p, bool stream)
        {
            Center = new Vector3(p.X, p.Y, p.Z);
            Normal = new Vector3(p.DirectionX, p.DirectionY, 0);
            Radius = p.Radius;
            Stream = stream;
        }
        public bool Near(Vector3 pos, float squared)
        {
            var d = pos - Center;
            return Vector3.Dot(d, d) <= squared;
        }

        public bool Crossed(Vector3 from, Vector3 to)
        {
            float a = Vector3.Dot(from - Center, Normal);
            float b = Vector3.Dot(to - Center, Normal);
            if (a == 0 || (a > 0 ? b > 0 : b < 0)) return false;
            return Near(from + (to - from) * (a / (a - b)), Radius * Radius);
        }

        public void Draw()
        {
            if (!Function.Call<bool>(Hash.IS_SPHERE_VISIBLE,Center.X,Center.Y,Center.Z,Radius*1.06f)) return;
            var eye = Function.Call<Vector3>(Hash.GET_FINAL_RENDERED_CAM_COORD);
            int segments = Near(eye, Radius*Radius*225) ? 48 : 24;
            var right = new Vector3(Normal.Y, -Normal.X, 0);
            var front = Center + Normal * (Vector3.Dot(eye - Center, Normal) >= 0 ? .015f : -.015f);
            int sector = segments / 8;
            Vector3 last = right;
            float prev = 1f;
            for (int i = 1; i <= segments; i++)
            {
                double angle = i * Math.PI * 2 / segments;
                var next = right * (float)Math.Cos(angle) + Vector3.WorldUp * (float)Math.Sin(angle);
                Face(Center, Center + last * Radius, Center + next * Radius, 192, 9, 24);
                Band(front, last, next, Radius, Radius, Radius * .024f);
                float scallop = 1f - .115f * (float)Math.Sin(Math.PI * (i % sector) / sector);
                for (int ring = 1; ring <= 4; ring++)
                {
                    float r = Radius * ring * .205f;
                    Band(front, last, next, r * prev, r * scallop, Radius * .009f);
                }
                if (i % sector == 0)
                {
                    var edge = (right * (float)-Math.Sin(angle) + Vector3.WorldUp * (float)Math.Cos(angle)) * (Radius * .012f);
                    var end = front + next * Radius;
                    Face(front-edge, front+edge, end+edge,255,255,255);
                    Face(front-edge, end+edge, end-edge,255,255,255);
                }
                last = next;
                prev = scallop;
            }
        }
        private static void Band(Vector3 center, Vector3 a, Vector3 b, float ra, float rb, float w)
        {
            var p = center + a * (ra-w);
            var q = center + b * (rb-w);
            var r = center + b * (rb+w);
            var t = center + a * (ra+w);
            Face(p,q,r,255,255,255);
            Face(p,r,t,255,255,255);
        }
        private static void Face(Vector3 a, Vector3 b, Vector3 c, int r, int g, int blue)
        {
            Function.Call(Hash.DRAW_POLY,a.X,a.Y,a.Z,b.X,b.Y,b.Z,c.X,c.Y,c.Z,r,g,blue,255);
            Function.Call(Hash.DRAW_POLY,c.X,c.Y,c.Z,b.X,b.Y,b.Z,a.X,a.Y,a.Z,r,g,blue,255);
        }
    }

    private readonly List<BallPortal> _portals = new List<BallPortal>();
    private bool _portalPreview, _portalModel, _portalFX;
    private float _gateRadius = 10, _gateLift;
    private int _gateStart, _lastBody;
    private Vector3 _lastPos;
    private PrefabPlacement _gateTarget;

    private void BeginPortal()
    {
        if (!IsSpoonerActive()) return;
        _portalPreview = true;
        _gateStart = Game.GameTime;
        _gateTarget = null;
        _menu.Visible = false;
    }

    private void PortalKey(Keys key)
    {
        if (key == Keys.Back) { _portalPreview = false; _menu.Visible = true; return; }
        if (key == Keys.Oemplus || key == Keys.Add) _gateRadius = Math.Min(30, _gateRadius + 1);
        if (key == Keys.OemMinus || key == Keys.Subtract) _gateRadius = Math.Max(2, _gateRadius - 1);
        if (key == Keys.PageUp) _gateLift += 1;
        if (key == Keys.PageDown) _gateLift = Math.Max(0, _gateLift - 1);
        if ((key != Keys.Return && key != Keys.Oem1) || _gateTarget == null ||
            Game.GameTime - _gateStart < 250 || !IsSpoonerActive()) return;
        _portalPreview = false;
        if (CapturingPreset) CompletePresetPlacement(_gateTarget);
        else _portals.Add(new BallPortal(_gateTarget, _streamEnabled));
    }

    private void PreviewGate()
    {
        _gateTarget = null;
        if (!IsSpoonerActive())
        {
            _portalPreview = false;
            if (CapturingPreset) CancelPresetPlacement();
            return;
        }
        var cam = ScriptCameraDirector.RenderingCam;
        var ray = World.Raycast(cam.Position, cam.Position + cam.Direction * 250f, IntersectFlags.Map | IntersectFlags.Objects);
        Screen.ShowSubtitle("РќР°РІРµРґРё РЅР° РѕСЃРЅРѕРІР°РЅРёРµ. +/- РґРёР°РјРµС‚СЂ " + 2*_gateRadius +
            " Рј, PgUp/PgDn РІС‹СЃРѕС‚Р° " + _gateLift + " Рј. Enter РїРѕСЃС‚Р°РІРёС‚СЊ, Backspace РѕС‚РјРµРЅРёС‚СЊ.", 100);
        if (!ray.DidHit) return;
        var dir = new Vector3(cam.Direction.X, cam.Direction.Y, 0);
        if (dir.Length() < .01f) dir = Vector3.WorldNorth;
        dir.Normalize();
        _gateTarget = new PrefabPlacement { Kind="Portal", X=ray.HitPosition.X, Y=ray.HitPosition.Y,
            Z=ray.HitPosition.Z + _gateRadius + _gateLift, DirectionX=dir.X, DirectionY=dir.Y, Radius=_gateRadius };
        new BallPortal(_gateTarget, false).Draw();
    }

    private void ClearPortals(bool all)
    {
        _portals.RemoveAll(p => all || p.Stream);
        _lastBody = 0;
        if (all || (_activeGate != null && _activeGate.Stream)) LeaveBall();
        if (_portals.Count == 0 && _activeGate == null) ReleasePortalAssets();
    }

    private const string GateFx = "scr_rcbarry2";
    private void ReleasePortalAssets()
    {
        if (_portalModel) Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, BowlingBallHash);
        if (_portalFX) Function.Call(Hash.REMOVE_NAMED_PTFX_ASSET, GateFx);
        _portalModel = _portalFX = false;
    }

    private void TickPortals()
    {
        try
        {
            CheckReturnedRig();
            if (_blockExit)
            {
                Function.Call(Hash.DISABLE_CONTROL_ACTION,0,75,true);
                Function.Call(Hash.DISABLE_CONTROL_ACTION,0,23,true);
                _blockExit = Game.IsKeyPressed(Keys.F);
            }
            if (_portalPreview) PreviewGate();
            if (Game.IsPaused || (_portals.Count == 0 && _activeGate == null)) { _lastBody = 0; return; }
            var ped = Game.Player.Character;
            if (_activeGate != null) { RollBall(); _lastBody = 0; }
            if (ped == null || !ped.Exists() || ped.IsDead) { _lastBody = 0; return; }
            Entity body = (Entity)ped.CurrentVehicle ?? ped;
            var pos = body.Position;
            var view = ScriptCameraDirector.RenderingCam;
            var observer = view != null && _activeGate == null ? view.Position : pos;
            bool available = ControlSession.Owner == null && ScriptCameraDirector.RenderingCam == null && !_portalPreview;
            bool track = available && _lastBody == body.Handle && (pos - _lastPos).Length() < 100;
            bool near = false;
            for (int gateIndex = 0; gateIndex < _portals.Count; gateIndex++)
            {
                var gate = _portals[gateIndex];
                float range = gate.Stream ? (gate.Loaded ? _streamSettings.UnloadRadius : _streamSettings.LoadRadius) : 350;
                range = Math.Max(range, gate.Radius + 30);
                gate.Loaded = gate.Near(observer, range * range) || gate.Near(pos, range * range);
                if (!gate.Loaded) continue;
                near = true;
                gate.Draw();
                if (!_portalModel || !Function.Call<bool>(Hash.HAS_MODEL_LOADED, BowlingBallHash))
                {
                    Function.Call(Hash.REQUEST_MODEL, BowlingBallHash);
                    _portalModel = true;
                }
                if (!_portalFX) { Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, GateFx); _portalFX = true; }
                if (track && gate.Crossed(_lastPos, pos))
                {
                    if (Function.Call<bool>(Hash.HAS_MODEL_LOADED, BowlingBallHash))
                    {
                        EnterBall(gate, body);
                        if (_activeGate == gate) _portals.RemoveAt(gateIndex);
                    }
                    else Screen.ShowSubtitle("РЁР°СЂ РµС‰С‘ Р·Р°РіСЂСѓР¶Р°РµС‚СЃСЏ. РџСЂРѕРµРґСЊ С‡РµСЂРµР· РєРѕР»СЊС†Рѕ РµС‰С‘ СЂР°Р·.", 2000);
                    available = false;
                    break;
                }
            }
            if (!near && _activeGate == null) ReleasePortalAssets();
            _lastBody = available ? body.Handle : 0;
            _lastPos = pos;
        }
        catch (Exception ex) { PluginLog.Error("BowlingPortal", ex); LeaveBall(); }
    }

    private readonly ControlSession _ride = new ControlSession();
    private BallPortal _activeGate;
    private Entity _carrier;
    private GTA.Camera _rideCam;
    private int _orb, _jumpTime, _jumpPressedAt;
    private bool _visibleBefore, _solidBefore, _fixedBefore, _safeBefore, _jumpDown, _exitDown, _blockExit;
    private float _orbRadius, _baseHeight;

    private sealed class PortalRig
    {
        public Vehicle Truck, Trailer;
        public Vector3 Offset, TruckRotation, TrailerRotation;
        public bool Visible, Solid, Frozen, Safe, Persistent, Physical;
        public ModPack.Weapons.WeaponsPlugin Coupling;
    }
    private PortalRig _rig, _returnCheck;
    private int _checkAt;
    private bool _retriedHitch;

    private void CheckReturnedRig()
    {
        var rig = _returnCheck;
        if (rig == null) return;
        if (Game.IsKeyPressed(Keys.J) || !rig.Truck.Exists() || !rig.Trailer.Exists() ||
            (rig.Truck.IsAttachedToTrailer && rig.Truck.TrailerVehicle == rig.Trailer) ||
            rig.Trailer.AttachedEntity == rig.Truck)
        {
            _returnCheck = null;
            return;
        }
        if (Game.GameTime - _checkAt < 0) return;
        if (!_retriedHitch && !rig.Physical && !rig.Truck.IsAttachedToTrailer &&
            (rig.Trailer.Position - rig.Truck.Position - rig.Offset).Length() < 2f)
        {
            _retriedHitch = true;
            _checkAt = Game.GameTime + 450;
            Function.Call(Hash.ATTACH_VEHICLE_TO_TRAILER, rig.Truck.Handle, rig.Trailer.Handle, 2.5f);
            return;
        }
        _returnCheck = null;
        PluginLog.Error("BowlingPortal", "Не удалось восстановить сцепку после выхода из шара");
        Screen.ShowSubtitle("~y~Прицеп вернулся, но сцепка не восстановилась.", 3500);
    }


    private static void StopRigPart(Vehicle part)
    {
        part.Velocity = Vector3.Zero;
        part.WorldRotationVelocity = Vector3.Zero;
    }

    private void HideTrailer(Vehicle truck)
    {
        if (truck == null) return;
        var coupling = ModPack.Weapons.WeaponsPlugin.CurrentCoupling;
        bool native = truck.IsAttachedToTrailer;
        Vehicle trailer = native ? truck.TrailerVehicle : coupling == null ? null : coupling.PortalTrailer(truck);
        if (trailer == null || !trailer.Exists())
        {
            if (native) throw new InvalidOperationException("Не удалось определить прицеп");
            return;
        }
        _rig = new PortalRig {
            Truck = truck, Trailer = trailer, Coupling = coupling, Physical = !native,
            Offset = trailer.Position - truck.Position, TruckRotation = truck.Rotation,
            TrailerRotation = trailer.Rotation, Visible = trailer.IsVisible, Solid = trailer.IsCollisionEnabled,
            Frozen = trailer.IsPositionFrozen, Safe = trailer.IsInvincible, Persistent = trailer.IsPersistent
        };
        if (coupling != null) coupling.SuspendPortalCoupling(true);
        trailer.IsPersistent = true;
        if (native) Function.Call(Hash.DETACH_VEHICLE_FROM_TRAILER, truck.Handle);
        else Function.Call(Hash.DETACH_ENTITY, trailer.Handle, true, true);
        trailer.IsPositionFrozen = true;
        trailer.IsCollisionEnabled = false;
        trailer.IsVisible = false;
        trailer.IsInvincible = true;
        StopRigPart(truck);
        StopRigPart(trailer);
    }

    private void ReturnTrailer()
    {
        var rig = _rig;
        _rig = null;
        if (rig == null) return;
        var trailer = rig.Trailer;
        var truck = rig.Truck;
        try
        {
            if (!trailer.Exists()) return;
            if (truck.Exists())
            {
                RestoreRide(() => {
                    truck.Rotation = rig.TruckRotation;
                    trailer.Rotation = rig.TrailerRotation;
                    var p = truck.Position + rig.Offset;
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, trailer.Handle,p.X,p.Y,p.Z,false,false,true);
                    StopRigPart(truck);
                    StopRigPart(trailer);
                });
            }
            RestoreRide(() => trailer.IsVisible = rig.Visible);
            RestoreRide(() => trailer.IsInvincible = rig.Safe);
            RestoreRide(() => trailer.IsCollisionEnabled = rig.Solid);
            RestoreRide(() => trailer.IsPositionFrozen = rig.Frozen);
            if (truck.Exists() && !truck.IsAttachedToTrailer && trailer.AttachedEntity != truck)
            {
                _returnCheck = rig;
                _retriedHitch = false;
                _checkAt = Game.GameTime + 350;
                Function.Call(Hash.SET_TRAILER_LEGS_RAISED, trailer.Handle);
                if (rig.Coupling != null) rig.Coupling.RestorePortalCoupling(truck, trailer, rig.Physical);
                else Function.Call(Hash.ATTACH_VEHICLE_TO_TRAILER, truck.Handle, trailer.Handle, 2.5f);
            }
        }
        finally
        {
            if (rig.Coupling != null) rig.Coupling.SuspendPortalCoupling(false);
            if (!rig.Persistent && trailer.Exists()) trailer.IsPersistent = false;
        }
    }

    private void EnterBall(BallPortal gate, Entity body)
    {
        if (!_ride.Acquire("Р‘РѕСѓР»РёРЅРіРѕРІС‹Р№ С€Р°СЂ", true)) return;
        _returnCheck = null;
        _activeGate = gate;
        Vector3 speed = body.Velocity;
        var initialCourse = new Vector3(speed.X, speed.Y, 0);
        if (initialCourse.Length() < .5f) initialCourse = gate.Normal;
        initialCourse.Normalize();
        var bounds = new Model(BowlingBallHash).Dimensions;
        _orbRadius = (bounds.Item2.Z - bounds.Item1.Z) * .5f;
        _baseHeight = body is Vehicle ? -body.Model.Dimensions.Item1.Z : 1f;
        var pos = body.Position;
        var ground = World.Raycast(pos + Vector3.WorldUp * .2f, pos - Vector3.WorldUp * (_orbRadius + 1),
            IntersectFlags.Map | IntersectFlags.Objects, body);
        if (ground.DidHit) pos.Z = Math.Max(pos.Z, ground.HitPosition.Z + _orbRadius + .04f);
        _visibleBefore = body.IsVisible;
        _solidBefore = body.IsCollisionEnabled;
        _fixedBefore = body.IsPositionFrozen;
        _safeBefore = body.IsInvincible;
        _carrier = body;
        HideTrailer(body as Vehicle);
        body.IsPositionFrozen = true;
        body.IsCollisionEnabled = false;
        body.IsVisible = false;
        body.IsInvincible = true;
        _ride.Player.IsVisible = false;
        _ride.Player.IsInvincible = true;
        _ride.Player.IsCollisionEnabled = false;
        _orb = Function.Call<int>(Hash.CREATE_OBJECT_NO_OFFSET, BowlingBallHash, pos.X,pos.Y,pos.Z,false,false,true);
        if (!ExistsAs(_orb, BowlingBallHash)) throw new InvalidOperationException("РќРµ СѓРґР°Р»РѕСЃСЊ СЃРѕР·РґР°С‚СЊ С€Р°СЂ");
        Function.Call(Hash.SET_ENTITY_DYNAMIC, _orb, true);
        Function.Call(Hash.ACTIVATE_PHYSICS, _orb);
        Function.Call(Hash.SET_ENTITY_VELOCITY, _orb,speed.X,speed.Y,speed.Z);
        _rideCam = GTA.Camera.Create("DEFAULT_SCRIPTED_CAMERA", pos - initialCourse * 8 + Vector3.WorldUp * 4, Vector3.Zero, 60f);
        if (_rideCam == null || !_rideCam.Exists()) throw new InvalidOperationException("РљР°РјРµСЂР° С€Р°СЂР° РЅРµРґРѕСЃС‚СѓРїРЅР°");
        _orbYaw = (float)Math.Atan2(initialCourse.X, initialCourse.Y);
        _orbElevation = .39f;
        _orbZoomDown = Game.IsKeyPressed(Keys.V);
        _orbDistance = OrbTargetDistance();
        FollowOrb(pos);
        _rideCam.IsActive = true;
        ScriptCameraDirector.StartRendering();
        Function.Call(Hash.RENDER_SCRIPT_CAMS,true,true,250,true,false);
        _exitDown = Game.IsKeyPressed(Keys.F);
        _jumpDown = Game.IsKeyPressed(Keys.Space);
        _jumpTime = _jumpPressedAt = Game.GameTime - 500;
        Burst(pos);
    }

    private static void Burst(Vector3 pos)
    {
        if (!Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED,GateFx)) return;
        Function.Call(Hash.USE_PARTICLE_FX_ASSET,GateFx);
        Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_AT_COORD,"scr_clown_bul",pos.X,pos.Y,pos.Z,
            0f,0f,0f,2.5f,false,false,false);
    }

    private float _orbYaw, _orbElevation, _orbDistance;
    private bool _orbZoomDown;
    private int _orbZoom;

    private float OrbTargetDistance()
    {
        return (5f + 2f * _orbRadius) * 1.65f * (_orbZoom == 0 ? 1f : _orbZoom == 1 ? 2f : 4f);
    }

    private void UpdateOrbView(float dt)
    {
        bool zoom = Game.IsKeyPressed(Keys.V);
        if (zoom && !_orbZoomDown) _orbZoom = (_orbZoom + 1) % 3;
        _orbZoomDown = zoom;
        _orbDistance += (OrbTargetDistance() - _orbDistance) * (1f - (float)Math.Exp(-10f * dt));

        // Mouse reports movement per frame, stick reports a turning rate.
        float scale = Function.Call<bool>(Hash.IS_USING_KEYBOARD_AND_MOUSE, 0) ? .16f : 3f * dt;
        _orbYaw += Function.Call<float>(Hash.GET_DISABLED_CONTROL_NORMAL, 0, 1) * scale;
        float vertical = Function.Call<float>(Hash.GET_DISABLED_CONTROL_NORMAL, 0, 2);
        _orbElevation = Math.Max(-.08f, Math.Min(1.4f, _orbElevation + vertical * scale));
    }

    private void FollowOrb(Vector3 pos)
    {
        float horizontal = _orbDistance * (float)Math.Cos(_orbElevation);
        _rideCam.Position = pos + new Vector3(-horizontal * (float)Math.Sin(_orbYaw),
            -horizontal * (float)Math.Cos(_orbYaw), .4f + _orbDistance * (float)Math.Sin(_orbElevation));
        Function.Call(Hash.POINT_CAM_AT_COORD,_rideCam.Handle,pos.X,pos.Y,pos.Z + .4f);
    }

    // Unit sphere in the ball's local axes. Three panels between each pair of spokes.
    private const int WebCols = 24, WebRows = 12;
    private static readonly Vector3[] WebNodes = BuildWebNodes();
    private readonly Vector3[] _webWorld = new Vector3[WebNodes.Length];

    private static Vector3[] BuildWebNodes()
    {
        var nodes = new Vector3[WebCols * (WebRows + 1)];
        for (int j = 0; j <= WebRows; j++)
        for (int i = 0; i < WebCols; i++)
        {
            double lon = i * 2 * Math.PI / WebCols;
            double lat = j * Math.PI / WebRows;
            if (i % 3 != 0) lat -= .10 * Math.Sin(2 * lat);
            nodes[j * WebCols + i] = new Vector3((float)(Math.Cos(lon) * Math.Sin(lat)),
                (float)(Math.Sin(lon) * Math.Sin(lat)), (float)Math.Cos(lat));
        }
        return nodes;
    }

    private static void OrbTriangle(Vector3 a, Vector3 b, Vector3 c, int r, int g, int blue)
    {
        Function.Call(Hash.DRAW_POLY,a.X,a.Y,a.Z,b.X,b.Y,b.Z,c.X,c.Y,c.Z,r,g,blue,255);
    }

    private static void WebThread(Vector3 a, Vector3 b, Vector3 center, float thickness)
    {
        Vector3 offset = Vector3.Cross(b - a, a - center);
        if (offset.Length() < .001f) return;
        offset.Normalize();
        offset *= thickness;
        a += (a - center) * .005f;
        b += (b - center) * .005f;
        OrbTriangle(a + offset, b + offset, b - offset, 255,255,255);
        OrbTriangle(a + offset, b - offset, a - offset, 255,255,255);
        OrbTriangle(b - offset, b + offset, a + offset, 255,255,255);
        OrbTriangle(a - offset, b - offset, a + offset, 255,255,255);
    }

    private void DrawOrbWeb(Entity orb, Vector3 center)
    {
        float radius = _orbRadius * 1.04f;
        Vector3 x = orb.RightVector * radius, y = orb.ForwardVector * radius, z = orb.UpVector * radius;
        Vector3 eye = _rideCam.Position - center;
        eye.Normalize();
        for (int k = 0; k < WebNodes.Length; k++)
        {
            Vector3 n = WebNodes[k];
            _webWorld[k] = center + x * n.X + y * n.Y + z * n.Z;
        }
        float thickness = Math.Max(.035f, _orbDistance * .0008f);
        for (int j = 0; j < WebRows; j++)
        for (int i = 0; i < WebCols; i++)
        {
            int k = j * WebCols + i, next = j * WebCols + (i + 1) % WebCols;
            Vector3 a = _webWorld[k], b = _webWorld[next];
            Vector3 c = _webWorld[next + WebCols], d = _webWorld[k + WebCols];
            Vector3 normal = ((a - center) + (c - center)) / (2f * radius);
            if (Vector3.Dot(normal, eye) < -.2f) continue;
            int red = (int)(174 + 68 * normal.Z + 12 * normal.X);
            OrbTriangle(a,b,c,red,9,22);
            OrbTriangle(a,c,d,red,9,22);
            OrbTriangle(c,b,a,red,9,22);
            OrbTriangle(d,c,a,red,9,22);
            if (i % 3 == 0) WebThread(a,d,center,thickness);
            if (j > 0 && j % 2 == 0) WebThread(a,b,center,thickness);
        }
    }

    private void RollBall()
    {
        Function.Call(Hash.DISABLE_ALL_CONTROL_ACTIONS, 0);
        bool exit = Game.IsKeyPressed(Keys.F);
        _blockExit = exit;
        if (!_ride.Valid || !_carrier.Exists() || _carrier.IsDead || !ExistsAs(_orb,BowlingBallHash) ||
            !_rideCam.Exists() || (exit && !_exitDown) ||
            (_carrier is Vehicle && (_ride.Player.CurrentVehicle == null || _ride.Player.CurrentVehicle.Handle != _carrier.Handle)))
        { LeaveBall(); return; }
        _exitDown = exit;
        Entity orb = Entity.FromHandle(_orb);
        var pos = orb.Position;
        Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET,_carrier.Handle,pos.X,pos.Y,pos.Z,false,false,true);
        if (_rig != null && _rig.Trailer.Exists())
        {
            var tail = pos + _rig.Offset;
            Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET,_rig.Trailer.Handle,tail.X,tail.Y,tail.Z,false,false,true);
        }
        var v = orb.Velocity;
        var flat = new Vector3(v.X,v.Y,0);
        float speed = flat.Length();
        float dt = Math.Min(.05f, Game.LastFrameTime);
        UpdateOrbView(dt);
        FollowOrb(pos);
        DrawOrbWeb(orb, pos);
        bool jump = Game.IsKeyPressed(Keys.Space);
        var change = Vector3.Zero;
        if (!MenuTextInput.Active)
        {
            int side = (Game.IsKeyPressed(Keys.D) ? 1 : 0) - (Game.IsKeyPressed(Keys.A) ? 1 : 0);
            var forward = new Vector3((float)Math.Sin(_orbYaw), (float)Math.Cos(_orbYaw), 0f);
            var right = new Vector3(forward.Y, -forward.X, 0f);
            float steering = Math.Min(32f, 15f + speed * .5f);
            if (Game.IsKeyPressed(Keys.S)) change -= flat * Math.Min(1, 10 * dt / Math.Max(.01f,speed));
            else if (Game.IsKeyPressed(Keys.W))
            {
                // Redirect momentum even above the acceleration cap, without snapping on camera turns.
                Vector3 desired = forward + right * side;
                desired.Normalize();
                float targetSpeed = speed + Math.Min(9f * dt, Math.Max(0f, 60f - speed));
                Vector3 correction = desired * targetSpeed - flat;
                change += correction * Math.Min(1f, steering * dt / Math.Max(.001f, correction.Length()));
                side = 0;
            }
            change += right * (side * steering * dt);

            int now = Game.GameTime;
            if (jump && !_jumpDown) _jumpPressedAt = now;
            if ((uint)(now - _jumpPressedAt) <= 180u && (uint)(now - _jumpTime) > 400u)
            {
                // A vertical ray travels farther than the radius on a steep ramp.
                var ground = World.Raycast(pos, pos - Vector3.WorldUp * (_orbRadius * 2f + .35f),
                    IntersectFlags.Map | IntersectFlags.Objects | IntersectFlags.Vehicles, orb);
                if (ground.DidHit && ground.SurfaceNormal.Z > .45f &&
                    (pos.Z - ground.HitPosition.Z) * ground.SurfaceNormal.Z <= _orbRadius + .35f)
                {
                    change.Z = Math.Max(0f, 12f - v.Z);
                    _jumpTime = now;
                }
            }
        }
        _jumpDown = jump;
        if (change.Length() > 0) orb.Velocity = v + change;
    }

    private static void RestoreRide(Action action)
    {
        try { action(); } catch (Exception ex) { PluginLog.Error("BowlingPortal: РІРѕР·РІСЂР°С‚",ex); }
    }

    private void LeaveBall()
    {
        if (_activeGate == null) return;
        _activeGate = null;
        _lastBody = 0;
        if (_rideCam != null)
        {
            RestoreRide(() => ScriptCameraDirector.StopRendering(false));
            RestoreRide(() => Function.Call(Hash.RENDER_SCRIPT_CAMS,false,false,0,true,false));
            RestoreRide(() => _rideCam.Delete());
            _rideCam = null;
        }
        RestoreRide(() => {
            if (!ExistsAs(_orb,BowlingBallHash)) return;
            var orb = Entity.FromHandle(_orb);
            var pos = orb.Position;
            orb.Delete();
            if (_carrier != null && _carrier.Exists())
            {
                var ray = World.Raycast(pos,pos - Vector3.WorldUp * (_orbRadius + .4f),
                    IntersectFlags.Map | IntersectFlags.Objects,_carrier);
                if (ray.DidHit) pos.Z = ray.HitPosition.Z + _baseHeight + .1f;
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET,_carrier.Handle,pos.X,pos.Y,pos.Z,false,false,true);
                Burst(pos);
            }
        });
        _orb = 0;
        if (_carrier != null && _carrier.Exists())
        {
            RestoreRide(() => _carrier.IsVisible = _visibleBefore);
            RestoreRide(() => _carrier.IsCollisionEnabled = _solidBefore);
            RestoreRide(() => _carrier.IsInvincible = _safeBefore);
            RestoreRide(() => _carrier.IsPositionFrozen = _fixedBefore);
        }
        RestoreRide(ReturnTrailer);
        _carrier = null;
        _ride.Dispose();
    }
}
}
