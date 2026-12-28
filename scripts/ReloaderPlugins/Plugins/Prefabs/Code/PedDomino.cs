using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI.Menus;
using ModPack.Core;
using Newtonsoft.Json;
using Screen = GTA.UI.Screen;

namespace ModPack.Prefabs
{
public sealed partial class PrefabsPlugin
{
    private const int DominoCount = 20;
    private const float Gap = 0.80f;
    private readonly List<DominoRow> _dominos = new List<DominoRow>();
    private List<List<int>> _pools = new List<List<int>>();
    private List<int> _poolEdit;
    private NativeMenu _lists, _members, _confirm;
    private bool _placing, _switching;
    private int _previewTime;
    private PrefabPlacement _target;
    private bool DominoBusy { get { return _switching || _placing || (_lists != null &&
        (_lists.Visible || _members.Visible || _confirm.Visible)); } }
    private string PoolsPath { get { return PluginStorage.FilePath("Prefabs", "DominoModels.json"); } }

    private static void CheckPools(string json)
    {
        var pools = JsonConvert.DeserializeObject<List<List<int>>>(json);
        if (pools == null || pools.Contains(null)) throw new System.IO.InvalidDataException("DominoModels");
    }

    private void SavePools()
    {
        try { SafeFiles.Write(PoolsPath, JsonConvert.SerializeObject(_pools), CheckPools); }
        catch (Exception ex)
        {
            PluginLog.Error("Domino save", ex);
            Screen.ShowSubtitle("~r~Не удалось сохранить списки домино.", 3000);
        }
    }

    private void SwitchDomino(NativeMenu from, NativeMenu to)
    {
        _switching = true;
        try { from.Visible = false; if (to != null) to.Visible = true; }
        finally { _switching = false; }
    }

    private static void DominoButton(NativeMenu menu, string title, Action run)
    {
        var item = new NativeItem(title);
        item.Activated += (s,e) => run();
        menu.Add(item);
    }

    private void InitDomino()
    {
        try
        {
            if (SafeFiles.Exists(PoolsPath))
                _pools = JsonConvert.DeserializeObject<List<List<int>>>(SafeFiles.Read(PoolsPath, CheckPools));
        }
        catch (Exception ex) { PluginLog.Error("Domino load", ex); }
        _lists = new NativeMenu("Домино из педов", "Выбери список для колонны из 20 педов");
        _members = new NativeMenu("Модели", "Добавление через Object Spooner");
        _confirm = new NativeMenu("Удалить список?", "Поставленные колонны сохранят свои модели");
        foreach (var m in new[]{_lists, _members, _confirm}) _pool.Add(m);
        _lists.Closed += (s,e) => { if (!_switching) _menu.Visible = true; };
        _members.Closed += (s,e) => { if (!_switching) { FillPools(); _lists.Visible = true; } };
        _confirm.Closed += (s,e) => { if (!_switching) _members.Visible = true; };
        DominoButton(_confirm, "Отмена", () => SwitchDomino(_confirm, _members));
        DominoButton(_confirm, "~r~Да, удалить", () => {
            _pools.Remove(_poolEdit); SavePools(); FillPools(); SwitchDomino(_confirm, _lists);
        });
        DominoButton(_menu, "~b~Домино из педов", () => { FillPools(); SwitchDomino(_menu, _lists); });
    }

    private void FillPools()
    {
        _lists.Clear();
        DominoButton(_lists, "~g~Создать список", () => {
            var models = new List<int>();
            _pools.Add(models); SavePools(); OpenPool(models);
        });
        foreach (var models in _pools)
        {
            var selected = models;
            DominoButton(_lists, "Список " + (_pools.IndexOf(models)+1) + " (" + models.Count + ")",
                () => OpenPool(selected));
        }
    }

    private void OpenPool(List<int> models)
    {
        _poolEdit = models;
        _members.Name = "Список " + (_pools.IndexOf(models)+1);
        _members.Clear();
        DominoButton(_members, "~g~Добавить педа под прицелом", () => {
            var cam = ScriptCameraDirector.RenderingCam;
            if (cam == null) return;
            var ray = World.Raycast(cam.Position, cam.Position + cam.Direction * 300f,
                IntersectFlags.Map | IntersectFlags.Objects | IntersectFlags.Vehicles | IntersectFlags.Peds,
                Game.Player.Character);
            Ped ped = ray.HitEntity as Ped;
            if (ped == null || !ped.Exists() || !ped.IsHuman || ped.Handle == Game.Player.Character.Handle)
            { Screen.ShowSubtitle("Наведи камеру на человека.", 2500); return; }
            int hash = ped.Model.Hash;
            if (models.Contains(hash)) { Screen.ShowSubtitle("Модель уже добавлена.", 2000); return; }
            models.Add(hash); SavePools(); OpenPool(models);
        });
        DominoButton(_members, "~g~Поставить домино (20 педов)", () => {
            if (models.Count == 0) { Screen.ShowSubtitle("Сначала добавь педа.", 2500); return; }
            _placing = true; _target = null; _previewTime = Game.GameTime;
            SwitchDomino(_members, null);
            Screen.ShowSubtitle("Наведи на начало ровной площадки. Enter или ; — подтвердить, Backspace — отменить.", 6000);
        });
        foreach (int hash in models)
        {
            int value = hash;
            DominoButton(_members, "~r~Убрать " + new Model(hash), () => {
                models.Remove(value); SavePools(); OpenPool(models);
            });
        }
        DominoButton(_members, "~r~Удалить список", () => {
            _confirm.SelectedIndex = 0; SwitchDomino(_members, _confirm);
        });
        if (!_members.Visible) SwitchDomino(_lists, _members);
    }

    private void DominoKey(Keys key)
    {
        if (!_placing) return;
        if (key == Keys.Back) { _placing = false; _members.Visible = true; return; }
        if ((key != Keys.Return && key != Keys.Oem1) || _target == null ||
            Game.GameTime - _previewTime < 250 || !IsSpoonerActive()) return;
        _placing = false;
        _target.DominoModels = new List<int>(_poolEdit);
        if (CapturingPreset) CompletePresetPlacement(_target);
        else AddDomino(_target, _streamEnabled);
    }

    private void PreviewDomino()
    {
        _target = null;
        var cam = ScriptCameraDirector.RenderingCam;
        var ray = World.Raycast(cam.Position, cam.Position + cam.Direction * 250f,
            IntersectFlags.Map | IntersectFlags.Objects);
        if (!ray.DidHit) return;
        Vector3 dir = new Vector3(cam.Direction.X, cam.Direction.Y, 0);
        if (dir.Length() < 0.01f) dir = Vector3.WorldNorth;
        dir.Normalize();
        Vector3 p = ray.HitPosition;
        _target = new PrefabPlacement { Kind="Domino", X=p.X, Y=p.Y, Z=p.Z,
            DirectionX=dir.X, DirectionY=dir.Y, Spacing=Gap };
        for (int i=0; i<DominoCount; i++, p += dir * Gap)
        {
            Color color = i == 0 ? Color.Lime : Color.FromArgb(170, 45, 205, 255);
            World.DrawMarker(MarkerType.Cylinder, p, Vector3.Zero, Vector3.Zero,
                new Vector3(.42f,.42f,1.45f), color);
            World.DrawMarker(MarkerType.Sphere, p + Vector3.WorldUp * 1.62f, Vector3.Zero, Vector3.Zero,
                new Vector3(.32f,.32f,.32f), color);
        }
    }
    private sealed class DominoRow
    {
        public Vector3 Start, Dir;
        public bool Stream, Loading;
        public int Since, Trigger = -1;
        public readonly bool[] Fallen = new bool[DominoCount];
        public readonly int[] FellAt = new int[DominoCount];
        public readonly bool[] Pushed = new bool[DominoCount];
        public readonly bool[] Done = new bool[DominoCount];
        public readonly bool[] Resting = new bool[DominoCount];
        public readonly int[] QuietSamples = new int[DominoCount];
        public readonly Vector3[] RestHead = new Vector3[DominoCount];
        public readonly Vector3[] RestHips = new Vector3[DominoCount];
        public int LastRestCheck;
        public int LastRetry;
        public readonly bool[] Armed = new bool[DominoCount];
        public readonly bool[] Grounded = new bool[DominoCount];
        public List<int> Models;
        public readonly List<Ped> Peds = new List<Ped>();
        public readonly List<int> Hashes = new List<int>();
        public bool Near(Vector3 pos, float squared)
        {
            for (int i=0; i<DominoCount; i++)
                if (DistanceSquared(pos, Start + Dir * (Gap*i)) <= squared) return true;
            return false;
        }
        public bool Alive(int i)
        {
            var ped = Peds[i];
            return ped.Exists() && ped.Handle != Game.Player.Character.Handle && ped.Model.Hash == Hashes[i];
        }
        public void Release()
        {
            if (Loading)
                foreach (int hash in Models) Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, hash);
            Loading = false;
        }
        public void Reset()
        {
            Release();
            for (int i=0; i<Peds.Count; i++)
                try { if (Alive(i)) Peds[i].Delete(); }
                catch (Exception ex) { PluginLog.Error("Domino cleanup", ex); }
            Array.Clear(Fallen,0,Fallen.Length);
            Array.Clear(Pushed,0,Pushed.Length);
            Array.Clear(Done,0,Done.Length);
            Array.Clear(Resting,0,Resting.Length);
            Array.Clear(QuietSamples,0,QuietSamples.Length);
            LastRestCheck = 0;
            Array.Clear(Armed,0,Armed.Length);
            Array.Clear(Grounded,0,Grounded.Length);
            Peds.Clear(); Hashes.Clear(); Trigger = -1;
        }
    }

    private void AddDomino(PrefabPlacement p, bool stream)
    {
        var dir = new Vector3(p.DirectionX,p.DirectionY,0);
        if (dir.Length() < .01f) return;
        dir.Normalize();
        var models = p.DominoModels.Distinct().Where(h => Function.Call<bool>(Hash.IS_MODEL_IN_CDIMAGE,h)
            && Function.Call<bool>(Hash.IS_MODEL_A_PED,h)).ToList();
        if (models.Count == 0) { Screen.ShowSubtitle("Нет доступных моделей домино.",3000); return; }
        _dominos.Add(new DominoRow { Start=new Vector3(p.X,p.Y,p.Z), Dir=dir, Models=models, Stream=stream });
    }

    private void ClearDomino(bool all)
    {
        foreach (var row in _dominos) if (all || row.Stream) row.Reset();
        _dominos.RemoveAll(r => all || r.Stream);
    }

    private static bool ReachedNext(DominoRow row, int i, int sign, int now)
    {
        int previous = i - sign;
        if (!row.Fallen[previous]) return false;
        int elapsed = unchecked(now - row.FellAt[previous]);
        if (elapsed < 100) return false;
        // Keep a gap or an unusually short model from stopping the wave.
        if (elapsed >= 380) return true;
        if (!row.Alive(previous) || !row.Alive(i)) return false;
        var ped = row.Peds[previous];
        if (Function.Call<bool>(Hash.IS_ENTITY_TOUCHING_ENTITY, ped.Handle, row.Peds[i].Handle))
            return true;
        Vector3 head = Function.Call<Vector3>(Hash.GET_PED_BONE_COORDS, ped.Handle, 0x796E, 0f, 0f, 0f);
        Vector3 remaining = row.Peds[i].Position - head;
        float along = sign * (remaining.X * row.Dir.X + remaining.Y * row.Dir.Y);
        float sideways = remaining.X * row.Dir.Y - remaining.Y * row.Dir.X;
        return elapsed >= 145 && along <= .34f && along >= -.2f && Math.Abs(sideways) < .48f;
    }

    private static void UpdateWave(DominoRow row, int now)
    {
        bool refresh = unchecked((uint)(now-row.LastRetry)) >= 200u;
        if (refresh) row.LastRetry = now;
        for (int i=0; i<DominoCount; i++)
        {
            int sign = i < row.Trigger ? -1 : 1;
            if (!row.Fallen[i])
            {
                if (i != row.Trigger && !ReachedNext(row,i,sign,now)) continue;
                row.Fallen[i] = true;
                row.FellAt[i] = now;
                // Free the receiver before impact, keeping its standing task until contact.
                for (int step = -1; step <= 1; step += 2)
                {
                    int next = i + step;
                    if (next < 0 || next >= DominoCount || row.Fallen[next] || !row.Alive(next)) continue;
                    row.Peds[next].IsPositionFrozen = false;
                    row.Peds[next].CanRagdoll = true;
                }
                if (!row.Alive(i)) continue;
                var ped = row.Peds[i];
                ped.IsPositionFrozen = false;
                ped.CanRagdoll = true;
                // End the standing task before motion begins. Never restart it mid-fall.
                if (!ped.IsDead)
                {
                    if (!ped.IsRagdoll)
                    {
                        Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY,ped.Handle);
                        Function.Call(Hash.SET_PED_TO_RAGDOLL,ped.Handle,60000,60000,0,false,false,false);
                    }
                    Function.Call(Hash.SET_ENTITY_HEALTH,ped.Handle,0,0);
                }
                continue;
            }

            if (row.Done[i]) continue;
            if (!row.Alive(i)) { row.Done[i] = true; continue; }
            var body = row.Peds[i];
            int age = unchecked(now-row.FellAt[i]);
            if (!body.IsDead && refresh)
                Function.Call(Hash.SET_ENTITY_HEALTH,body.Handle,0,0);
            if (!row.Pushed[i])
            {
                // A dead ped is still a physics body. Give it one impulse after the transition.
                if (!body.IsRagdoll && age < 80) continue;
                row.Pushed[i] = true;
                // Carry the hips forward as the upper body tips. Preserve incoming momentum.
                Vector3 forward = row.Dir * sign;
                Vector3 speed = body.Velocity;
                float along = speed.X * forward.X + speed.Y * forward.Y;
                float carry = i == row.Trigger ? 1.65f : 1.35f;
                if (along < carry) body.Velocity = speed + forward * (carry - along);
                Vector3 push = forward * (i == row.Trigger ? 2.15f : 1.65f);
                Function.Call(Hash.APPLY_FORCE_TO_ENTITY,body.Handle,1,
                    push.X,push.Y,0f, 0f,0f,.52f, 0,false,false,true,false,false);
            }
            row.Done[i] = body.IsDead;
        }
    }

    private static bool WithinRestRange(Vector3 a, Vector3 b)
    {
        Vector3 d = a - b;
        return d.X*d.X + d.Y*d.Y + d.Z*d.Z <= .05f*.05f;
    }

    private static void SettleDomino(DominoRow row, int now)
    {
        if (unchecked((uint)(now-row.LastRestCheck)) < 150u) return;
        row.LastRestCheck = now;
        for (int i=0; i<DominoCount; i++)
        {
            if (row.Resting[i] || !row.Done[i] || unchecked(now-row.FellAt[i]) < 1500) continue;
            if (!row.Alive(i)) { row.Resting[i] = true; continue; }
            var body = row.Peds[i];
            if (!body.IsDead || body.IsInAir) { row.QuietSamples[i] = 0; continue; }
            var head = Function.Call<Vector3>(Hash.GET_PED_BONE_COORDS,body.Handle,0x796E,0f,0f,0f);
            var hips = Function.Call<Vector3>(Hash.GET_PED_BONE_COORDS,body.Handle,0x2E28,0f,0f,0f);
            if (Math.Abs(head.Z-hips.Z) > .42f) { row.QuietSamples[i] = 0; continue; }
            // Compare against a fixed pose so slow sliding cannot count as rest.
            if (row.QuietSamples[i] == 0 || !WithinRestRange(head,row.RestHead[i]) ||
                !WithinRestRange(hips,row.RestHips[i]))
            {
                row.RestHead[i] = head;
                row.RestHips[i] = hips;
                row.QuietSamples[i] = 1;
                continue;
            }
            if (++row.QuietSamples[i] < 4) continue;
            body.Velocity = Vector3.Zero;
            body.IsPositionFrozen = true;
            row.Resting[i] = true;
        }
    }

    private void TickDomino()
    {
        if (DominoBusy && !IsSpoonerActive())
        {
            _placing = false;
            foreach (var m in new[]{_lists,_members,_confirm}) if (m.Visible) SwitchDomino(m,null);
            if (CapturingPreset) CancelPresetPlacement();
        }
        if (_placing) PreviewDomino();
        if (_dominos.Count == 0) return;
        var player = Game.Player.Character;
        if (player == null || !player.Exists()) return;
        var pos = player.Position;
        int now = Game.GameTime, budget = 4;
        for (int k=_dominos.Count-1; k>=0; k--)
        {
            var row = _dominos[k];
            try
            {
                if (row.Stream && !row.Near(pos, _streamSettings.UnloadRadius * _streamSettings.UnloadRadius))
                { if (row.Loading || row.Peds.Count > 0) row.Reset(); continue; }
                if (row.Peds.Count < DominoCount)
                {
                    if (budget <= 0) continue;
                    if (!row.Loading)
                    {
                        if (row.Stream && !row.Near(pos, _streamSettings.LoadRadius * _streamSettings.LoadRadius)) continue;
                        if (World.PedCapacity - World.PedCount < DominoCount + 5) continue;
                        row.Loading = true; row.Since = now;
                        foreach (int h in row.Models) Function.Call(Hash.REQUEST_MODEL,h);
                    }
                    var ready = row.Models.Where(h => Function.Call<bool>(Hash.HAS_MODEL_LOADED,h)).ToList();
                    if (ready.Count < row.Models.Count && now-row.Since < 5000) continue;
                    if (ready.Count == 0) throw new InvalidOperationException("Domino model timeout");
                    while (budget > 0 && row.Peds.Count < DominoCount)
                    {
                        if (World.PedCapacity - World.PedCount <= 5) break;
                        budget--;
                        int i = row.Peds.Count;
                        var choices = ready.Count > 1 && i > 0 ? ready.Where(v => v != row.Hashes[i-1]).ToList() : ready;
                        int h = choices[_random.Next(choices.Count)];
                        var model = new Model(h);
                        var point = row.Start + row.Dir * (Gap*i);
                        var floor = World.Raycast(point + Vector3.WorldUp * 1.5f,
                            point - Vector3.WorldUp * 1.5f, IntersectFlags.Map | IntersectFlags.Objects);
                        if (floor.DidHit) point.Z = floor.HitPosition.Z;
                        // Let the character controller settle the feet before locking the pose.
                        point.Z += .98f;
                        var ped = World.CreatePed(model,point,
                            (float)(Math.Atan2(-row.Dir.X,row.Dir.Y)*180/Math.PI));
                        if (ped == null || !ped.Exists()) throw new InvalidOperationException("Domino spawn failed");
                        row.Peds.Add(ped); row.Hashes.Add(h);
                        ped.CanRagdoll = false;
                        ped.IsPositionFrozen = false;
                        Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, ped.Handle,
                            point.X, point.Y, point.Z, true, true, true);
                        ped.Velocity = Vector3.Zero;
                        ped.IsPersistent = true;
                        ped.BlockPermanentEvents = true;
                        Function.Call(Hash.TASK_STAND_STILL,ped.Handle,-1);
                    }
                    if (row.Peds.Count == DominoCount) { row.Release(); row.Since = now; }
                    continue;
                }
                if (row.Trigger < 0)
                {
                    for (int i=0; i<DominoCount; i++)
                    {
                        if (!row.Alive(i)) continue;
                        var ped = row.Peds[i];
                        if (ped.IsDead) continue;
                        if (!row.Grounded[i] && now-row.Since >= 350 && !ped.IsInAir &&
                            Math.Abs(ped.Velocity.Z) < .04f &&
                            Function.Call<bool>(Hash.HAS_COLLISION_LOADED_AROUND_ENTITY,ped.Handle))
                        {
                            ped.IsPositionFrozen = true;
                            row.Grounded[i] = true;
                        }
                        float distanceSquared = DistanceSquared(pos, ped.Position);
                        // A missing contact on the first physics tick is not proof of separation.
                        if (!row.Armed[i])
                        {
                            row.Armed[i] = distanceSquared > 1.44f;
                            continue;
                        }
                        if (distanceSquared > 9f ||
                            !Function.Call<bool>(Hash.IS_ENTITY_TOUCHING_ENTITY,ped.Handle,player.Handle)) continue;
                        CrashDiagnostics.Event("Prefabs", "Domino player contact, index=" + i);
                        row.Trigger = i; row.LastRetry = now; break;
                    }
                }
                if (row.Trigger < 0) continue;
                if (!row.Done.All(done => done)) UpdateWave(row, now);
                if (!row.Resting.All(rest => rest)) SettleDomino(row, now);
            }
            catch (Exception ex)
            {
                PluginLog.Error("Ped domino",ex);
                row.Reset(); _dominos.RemoveAt(k);
                Screen.ShowSubtitle("~r~Не удалось собрать домино. Проверь журнал.",3000);
            }
        }
    }
}
}
