using System;
using System.Collections.Generic;
using System.Drawing;
using System.Web.Script.Serialization;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI.Menus;
using ModPack.Core;

namespace ModPack.Paint
{
    public partial class PaintPlugin
    {
        public sealed class PresetShuffleGroup
        {
            public string Id { get; set; }
            public string Kind { get; set; }
            public List<PresetShuffleMember> Members { get; set; }
        }

        public sealed class PresetShuffleMember
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public int ModelHash { get; set; }
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }
            public float LastX { get; set; }
            public float LastY { get; set; }
            public float LastZ { get; set; }
            [ScriptIgnore] public int RuntimeHandle { get; set; }
        }

        private NativeMenu _presetShuffleMenu, _presetShuffleTypesMenu;
        private NativeMenu _presetShuffleMembersMenu, _presetShuffleConfirmMenu;
        private PresetShuffleGroup _editingShuffleGroup;
        private int _shufflePreviewTick;
        private List<Entity> _shufflePreviewEntities;

        private sealed class ShuffleParticipant
        {
            public PresetShuffleMember Member;
            public Entity Entity;
            public Vector3 Position;
            public Vector3 Velocity;
        }

        private static bool ValidShuffleKind(string kind)
        {
            return kind == "Ped" || kind == "Prop" || kind == "Vehicle";
        }

        private static bool FiniteShuffleCoordinate(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static List<PresetShuffleGroup> NormalizeShuffleGroups(List<PresetShuffleGroup> groups)
        {
            var result = new List<PresetShuffleGroup>();
            if (groups == null) return result;
            var groupIds = new HashSet<string>();
            foreach (PresetShuffleGroup group in groups)
            {
                if (group == null || !ValidShuffleKind(group.Kind) || result.Count >= 50) continue;
                string id = string.IsNullOrEmpty(group.Id) ? Guid.NewGuid().ToString("N") : group.Id;
                if (!groupIds.Add(id)) continue;
                var normalized = new PresetShuffleGroup { Id = id, Kind = group.Kind,
                    Members = new List<PresetShuffleMember>() };
                var memberIds = new HashSet<string>();
                if (group.Members != null)
                    foreach (PresetShuffleMember member in group.Members)
                    {
                        if (member == null || member.ModelHash == 0 || normalized.Members.Count >= 100 ||
                            !FiniteShuffleCoordinate(member.X) || !FiniteShuffleCoordinate(member.Y) ||
                            !FiniteShuffleCoordinate(member.Z)) continue;
                        string memberId = string.IsNullOrEmpty(member.Id) ? Guid.NewGuid().ToString("N") : member.Id;
                        if (!memberIds.Add(memberId)) continue;
                        normalized.Members.Add(new PresetShuffleMember {
                            Id = memberId, Name = member.Name ?? member.ModelHash.ToString("X8"),
                            ModelHash = member.ModelHash, X = member.X, Y = member.Y, Z = member.Z,
                            LastX = FiniteShuffleCoordinate(member.LastX) ? member.LastX : member.X,
                            LastY = FiniteShuffleCoordinate(member.LastY) ? member.LastY : member.Y,
                            LastZ = FiniteShuffleCoordinate(member.LastZ) ? member.LastZ : member.Z,
                            RuntimeHandle = member.RuntimeHandle
                        });
                    }
                result.Add(normalized);
            }
            return result;
        }

        private static List<PresetShuffleGroup> CloneShuffleGroups(List<PresetShuffleGroup> groups)
        {
            return NormalizeShuffleGroups(groups);
        }

        private void InitializePresetShuffleMenus()
        {
            _presetShuffleMenu = new NativeMenu("Перемешивание", "Списки выбранных сущностей");
            _presetShuffleTypesMenu = new NativeMenu("Создать список", "Выбери тип сущностей");
            _presetShuffleMembersMenu = new NativeMenu("Участники", "Выбранные сущности");
            _presetShuffleConfirmMenu = new NativeMenu("Удалить?", "Подтверждение");
        }

        private void HookPresetShuffleMenus()
        {
            _presetShuffleMenu.Closed += (s, e) => ReturnToPresetMenu(_presetEditMenu);
            _presetShuffleTypesMenu.Closed += (s, e) => ReturnToPresetMenu(_presetShuffleMenu);
            _presetShuffleMembersMenu.Closed += (s, e) => ReturnToPresetMenu(_presetShuffleMenu);
            _presetShuffleConfirmMenu.Closed += (s, e) => ReturnToPresetMenu(_presetShuffleMembersMenu);
        }

        private void ClosePresetShuffleMenus()
        {
            _presetShuffleConfirmMenu.Visible = false;
            _presetShuffleMembersMenu.Visible = false;
            _presetShuffleTypesMenu.Visible = false;
            _presetShuffleMenu.Visible = false;
            _shufflePreviewEntities = null;
        }

        private static string ShuffleKindName(string kind)
        {
            return kind == "Ped" ? "Педы" : kind == "Prop" ? "Объекты" : "Машины";
        }

        private bool _editingSpin;
        private List<PresetShuffleGroup> EditingEntityGroups
        {
            get { return _editingSpin ? _draftPreset.SpinGroups : _draftPreset.ShuffleGroups; }
        }

        private void OpenPresetShuffleGroups(bool spin)
        {
            _editingSpin = spin;
            _presetShuffleMenu.Name = spin ? "Вращение" : "Перемешивание";
            RefreshPresetShuffleGroups();
            ShowMenu(_presetEditMenu, _presetShuffleMenu);
        }

        private void RefreshPresetShuffleGroups()
        {
            _presetShuffleMenu.Clear();
            if (_editingSpin) AddSpinSettings(_presetShuffleMenu);
            var create = new NativeItem("~g~Создать список", "Сначала выбери тип сущностей");
            create.Activated += (s, e) =>
            {
                _presetShuffleTypesMenu.Clear();
                foreach (string kind in new[] { "Ped", "Prop", "Vehicle" })
                {
                    string selectedKind = kind;
                    var item = new NativeItem(ShuffleKindName(kind));
                    item.Activated += (sender, args) =>
                    {
                        if (EditingEntityGroups.Count >= 50)
                        {
                            GTA.UI.Screen.ShowSubtitle("~y~Достигнут предел списков.", 3000);
                            return;
                        }
                        var group = new PresetShuffleGroup { Id = Guid.NewGuid().ToString("N"),
                            Kind = selectedKind, Members = new List<PresetShuffleMember>() };
                        EditingEntityGroups.Add(group);
                        if (!CommitPresetEdit()) { EditingEntityGroups.Remove(group); return; }
                        _editingShuffleGroup = group;
                        RefreshPresetShuffleGroups();
                        RefreshPresetShuffleMembers();
                        ShowMenu(_presetShuffleTypesMenu, _presetShuffleMembersMenu);
                    };
                    _presetShuffleTypesMenu.Add(item);
                }
                ShowMenu(_presetShuffleMenu, _presetShuffleTypesMenu);
            };
            _presetShuffleMenu.Add(create);
            int index = 0;
            foreach (PresetShuffleGroup group in EditingEntityGroups)
            {
                index++;
                PresetShuffleGroup selected = group;
                var item = new NativeItem("~b~" + ShuffleKindName(group.Kind) + " " + index +
                    " (" + group.Members.Count + ")", "Открыть список выбранных сущностей");
                item.Activated += (s, e) =>
                {
                    _editingShuffleGroup = selected;
                    RefreshPresetShuffleMembers();
                    ShowMenu(_presetShuffleMenu, _presetShuffleMembersMenu);
                };
                _presetShuffleMenu.Add(item);
            }
        }

        private void ConfirmShuffleRemoval(string title, Action remove)
        {
            _presetShuffleConfirmMenu.Name = title;
            _presetShuffleConfirmMenu.Clear();
            var no = new NativeItem("Нет");
            no.Activated += (s, e) => ShowMenu(_presetShuffleConfirmMenu, _presetShuffleMembersMenu);
            _presetShuffleConfirmMenu.Add(no);
            var yes = new NativeItem("~r~Да, удалить");
            yes.Activated += (s, e) => remove();
            _presetShuffleConfirmMenu.Add(yes);
            _presetShuffleConfirmMenu.SelectedIndex = 0;
            ShowMenu(_presetShuffleMembersMenu, _presetShuffleConfirmMenu);
        }

        private void RefreshPresetShuffleMembers()
        {
            PresetShuffleGroup group = _editingShuffleGroup;
            _presetShuffleMembersMenu.Name = ShuffleKindName(group.Kind);
            _presetShuffleMembersMenu.Clear();
            var add = new NativeItem("~g~Добавить под прицелом", "Выбрать только одну наведённую сущность");
            add.Activated += (s, e) =>
            {
                try
                {
                    Entity entity = GetAimedShuffleEntity(group.Kind);
                    if (entity == null)
                    {
                        GTA.UI.Screen.ShowSubtitle("~y~Наведи камеру Spooner на " +
                            ShuffleKindName(group.Kind).ToLowerInvariant() + ".", 3000);
                        return;
                    }
                    if (group.Members.Count >= 100)
                    {
                        GTA.UI.Screen.ShowSubtitle("~y~Достигнут предел участников.", 3000);
                        return;
                    }
                    if (EditingEntityGroups.Exists(other => other.Members.Exists(existing =>
                        existing.RuntimeHandle == entity.Handle && existing.RuntimeHandle != 0)))
                    {
                        GTA.UI.Screen.ShowSubtitle("~y~Эта сущность уже выбрана.", 3000);
                        return;
                    }
                    Vector3 pos = entity.Position;
                    var member = new PresetShuffleMember { Id = Guid.NewGuid().ToString("N"),
                        Name = "0x" + ((uint)entity.Model.Hash).ToString("X8"), ModelHash = entity.Model.Hash,
                        X = pos.X, Y = pos.Y, Z = pos.Z,
                        LastX = pos.X, LastY = pos.Y, LastZ = pos.Z, RuntimeHandle = entity.Handle };
                    group.Members.Add(member);
                    if (!CommitPresetEdit()) group.Members.Remove(member);
                    RefreshPresetShuffleMembers();
                }
                catch (Exception ex) { PluginLog.Error("RainbowPaint: AddShuffleMember", ex); }
            };
            _presetShuffleMembersMenu.Add(add);
            int memberIndex = 0;
            foreach (PresetShuffleMember member in new List<PresetShuffleMember>(group.Members))
            {
                memberIndex++;
                PresetShuffleMember selected = member;
                var item = new NativeItem("~r~Убрать " + memberIndex + ": " + member.Name,
                    "Координаты: " + member.X.ToString("0.0") + ", " +
                    member.Y.ToString("0.0") + ", " + member.Z.ToString("0.0"));
                item.Activated += (s, e) => ConfirmShuffleRemoval("Убрать участника?", () =>
                {
                    group.Members.Remove(selected);
                    if (!CommitPresetEdit()) group.Members.Add(selected);
                    RefreshPresetShuffleMembers();
                    ShowMenu(_presetShuffleConfirmMenu, _presetShuffleMembersMenu);
                });
                _presetShuffleMembersMenu.Add(item);
            }
            var delete = new NativeItem("~r~Удалить весь список", "Удалить группу с участниками");
            delete.Activated += (s, e) => ConfirmShuffleRemoval("Удалить список?", () =>
            {
                EditingEntityGroups.Remove(group);
                if (!CommitPresetEdit()) EditingEntityGroups.Add(group);
                _editingShuffleGroup = null;
                RefreshPresetShuffleGroups();
                ShowMenu(_presetShuffleConfirmMenu, _presetShuffleMenu);
            });
            _presetShuffleMembersMenu.Add(delete);
            _shufflePreviewEntities = null;
        }

        private Entity GetAimedShuffleEntity(string kind)
        {
            if (!IsSpoonerModeActive()) return null;
            GTA.Camera camera = ScriptCameraDirector.RenderingCam;
            if (camera == null || !camera.Exists()) return null;
            Vector3 origin = camera.Position;
            Vector3 direction = camera.Direction;
            direction.Normalize();
            RaycastResult ray = World.Raycast(origin, origin + direction * 300f,
                IntersectFlags.Map | IntersectFlags.Objects | IntersectFlags.Vehicles | IntersectFlags.Peds,
                Game.Player.Character);
            float limit = ray.DidHit ? Math.Min(300f, (ray.HitPosition - origin).Length() + 0.15f) : 300f;
            Entity best = null;
            float bestDistance = limit;
            foreach (Entity candidate in GetShuffleWorldEntities(kind))
            {
                try
                {
                    if (!IsShuffleEntityEligible(candidate, kind)) continue;
                    float distance;
                    if (!TryShuffleRayBox(origin, direction, candidate, out distance) ||
                        distance > bestDistance) continue;
                    best = candidate;
                    bestDistance = distance;
                }
                catch (Exception ex) { PluginLog.Error("RainbowPaint: InspectShuffleAim", ex); }
            }
            if (best != null) return best;
            Entity hit = ray.DidHit ? ray.HitEntity : null;
            return IsShuffleEntityEligible(hit, kind) ? hit : null;
        }

        private static float ShuffleDot(Vector3 first, Vector3 second)
        {
            return first.X * second.X + first.Y * second.Y + first.Z * second.Z;
        }

        private static bool ShuffleRaySlab(float origin, float direction, float min, float max,
            ref float entry, ref float exit)
        {
            if (Math.Abs(direction) < 0.00001f) return origin >= min && origin <= max;
            float first = (min - origin) / direction;
            float second = (max - origin) / direction;
            if (first > second) { float swap = first; first = second; second = swap; }
            entry = Math.Max(entry, first);
            exit = Math.Min(exit, second);
            return entry <= exit;
        }

        private static bool TryShuffleRayBox(Vector3 origin, Vector3 direction, Entity entity,
            out float distance)
        {
            distance = 0f;
            Vector3 center = entity.Position;
            Vector3 x = entity.GetOffsetPosition(new Vector3(1f, 0f, 0f)) - center;
            Vector3 y = entity.GetOffsetPosition(new Vector3(0f, 1f, 0f)) - center;
            Vector3 z = entity.GetOffsetPosition(new Vector3(0f, 0f, 1f)) - center;
            x.Normalize(); y.Normalize(); z.Normalize();
            var dimensions = entity.Model.Dimensions;
            Vector3 offset = origin - center;
            const float margin = 0.08f;
            float entry = 0f;
            float exit = 300f;
            if (!ShuffleRaySlab(ShuffleDot(offset, x), ShuffleDot(direction, x),
                dimensions.Item1.X - margin, dimensions.Item2.X + margin, ref entry, ref exit) ||
                !ShuffleRaySlab(ShuffleDot(offset, y), ShuffleDot(direction, y),
                dimensions.Item1.Y - margin, dimensions.Item2.Y + margin, ref entry, ref exit) ||
                !ShuffleRaySlab(ShuffleDot(offset, z), ShuffleDot(direction, z),
                dimensions.Item1.Z - margin, dimensions.Item2.Z + margin, ref entry, ref exit)) return false;
            distance = entry;
            return entry <= 300f;
        }

        private bool IsShuffleEntityEligible(Entity entity, string kind)
        {
            if (entity == null || !entity.Exists() ||
                Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, entity.Handle)) return false;
            if (kind == "Ped")
            {
                Ped ped = entity as Ped;
                return ped != null && ped.Handle != Game.Player.Character.Handle &&
                    !Function.Call<bool>(Hash.IS_PED_IN_ANY_VEHICLE, ped.Handle, false);
            }
            if (kind == "Vehicle")
            {
                Vehicle vehicle = entity as Vehicle;
                return vehicle != null && !VehicleHasOccupants(vehicle);
            }
            return kind == "Prop" && entity is Prop;
        }

        private Entity[] GetShuffleWorldEntities(string kind)
        {
            if (kind == "Ped") return World.GetAllPeds() ?? new Ped[0];
            if (kind == "Vehicle") return World.GetAllVehicles() ?? new Vehicle[0];
            return World.GetAllProps() ?? new Prop[0];
        }

        private List<ShuffleParticipant> ResolveShuffleParticipants(PresetShuffleGroup group, Entity[] candidates = null, HashSet<int> reserved = null)
        {
            var result = new List<ShuffleParticipant>();
            var used = reserved ?? new HashSet<int>();
            Entity[] world = candidates ?? GetShuffleWorldEntities(group.Kind);
            foreach (PresetShuffleMember member in group.Members)
            {
                Entity best = null;
                float bestDistance = float.MaxValue;
                Entity live = member.RuntimeHandle != 0 ? Entity.FromHandle(member.RuntimeHandle) : null;
                if (live != null && live.Exists() && live.Model.Hash == member.ModelHash &&
                    !used.Contains(live.Handle) && IsShuffleEntityEligible(live, group.Kind) &&
                    Math.Min((live.Position - new Vector3(member.X, member.Y, member.Z)).Length(),
                        (live.Position - new Vector3(member.LastX, member.LastY, member.LastZ)).Length()) <= 4f)
                    best = live;
                if (best == null)
                {
                    Vector3 first = new Vector3(member.X, member.Y, member.Z);
                    Vector3 last = new Vector3(member.LastX, member.LastY, member.LastZ);
                    foreach (Entity candidate in world)
                    {
                        if (candidate == null || !candidate.Exists() ||
                            candidate.Model.Hash != member.ModelHash || used.Contains(candidate.Handle) ||
                            !IsShuffleEntityEligible(candidate, group.Kind)) continue;
                        float distance = Math.Min((candidate.Position - first).Length(),
                            (candidate.Position - last).Length());
                        if (distance <= 4f && distance < bestDistance)
                        {
                            best = candidate;
                            bestDistance = distance;
                        }
                    }
                }
                if (best == null) continue;
                used.Add(best.Handle);
                member.RuntimeHandle = best.Handle;
                result.Add(new ShuffleParticipant { Member = member, Entity = best,
                    Position = best.Position, Velocity = best.Velocity });
            }
            return result;
        }

        private void ApplyPresetShuffle()
        {
            int moved = 0;
            foreach (PresetShuffleGroup group in _presetRun.ShuffleGroups)
            {
                try
                {
                    List<ShuffleParticipant> participants = ResolveShuffleParticipants(group);
                    if (participants.Count < 2) continue;
                    int[] destinations = new int[participants.Count];
                    for (int i = 0; i < destinations.Length; i++) destinations[i] = i;
                    for (int i = destinations.Length - 1; i > 0; i--)
                    {
                        int j = _rng.Next(i);
                        int temporary = destinations[i];
                        destinations[i] = destinations[j];
                        destinations[j] = temporary;
                    }
                    try
                    {
                        for (int i = 0; i < participants.Count; i++)
                        {
                            ShuffleParticipant participant = participants[i];
                            Vector3 target = participants[destinations[i]].Position;
                            Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, participant.Entity.Handle,
                                target.X, target.Y, target.Z, false, false, true);
                            if ((participant.Entity.Position - target).Length() > 2f)
                                throw new InvalidOperationException("Shuffle teleport failed: " + participant.Entity.Handle);
                            participant.Entity.Velocity = participant.Velocity;
                        }
                    }
                    catch
                    {
                        foreach (ShuffleParticipant participant in participants)
                            try
                            {
                                if (!participant.Entity.Exists()) continue;
                                Vector3 pos = participant.Position;
                                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, participant.Entity.Handle,
                                    pos.X, pos.Y, pos.Z, false, false, true);
                                participant.Entity.Velocity = participant.Velocity;
                            }
                            catch (Exception rollbackError) { PluginLog.Error("RainbowPaint: ShuffleRollback", rollbackError); }
                        throw;
                    }
                    moved += participants.Count;
                    foreach (int i in destinations)
                    {
                        ShuffleParticipant participant = participants[i];
                        Vector3 pos = participant.Entity.Position;
                        participant.Member.LastX = pos.X;
                        participant.Member.LastY = pos.Y;
                        participant.Member.LastZ = pos.Z;
                    }
                }
                catch (Exception ex) { PluginLog.Error("RainbowPaint: ApplyShuffleGroup", ex); }
            }
            CrashDiagnostics.Event("RainbowPaint", "Preset shuffle moved=" + moved);
            if (moved > 0)
            {
                RememberSpinPositions();
                SaveShuffleMemberPositions();
            }
        }

        private void SaveShuffleMemberPositions()
        {
            PaintPreset saved = _presets.Find(item => item.Id == _presetRun.Id);
            if (saved == null) return;
            foreach (PresetShuffleGroup runGroup in _presetRun.ShuffleGroups)
            {
                PresetShuffleGroup savedGroup = saved.ShuffleGroups.Find(item => item.Id == runGroup.Id);
                if (savedGroup == null) continue;
                foreach (PresetShuffleMember runMember in runGroup.Members)
                {
                    PresetShuffleMember savedMember = savedGroup.Members.Find(item => item.Id == runMember.Id);
                    if (savedMember == null) continue;
                    savedMember.LastX = runMember.LastX;
                    savedMember.LastY = runMember.LastY;
                    savedMember.LastZ = runMember.LastZ;
                    savedMember.RuntimeHandle = runMember.RuntimeHandle;
                }
            }
            SavePresets();
        }

        private void DrawPresetShuffleMarkers()
        {
            if (_presetShuffleMembersMenu == null || !_presetShuffleMembersMenu.Visible ||
                _editingShuffleGroup == null || !IsSpoonerModeActive()) return;
            try
            {
                int now = Game.GameTime;
                if (_shufflePreviewEntities == null || unchecked((uint)(now - _shufflePreviewTick)) >= 1000u)
                {
                    _shufflePreviewEntities = new List<Entity>();
                    foreach (ShuffleParticipant participant in ResolveShuffleParticipants(_editingShuffleGroup))
                        _shufflePreviewEntities.Add(participant.Entity);
                    _shufflePreviewTick = now;
                }
                foreach (Entity entity in _shufflePreviewEntities)
                {
                    if (entity == null || !entity.Exists()) continue;
                    Vector3 pos = entity.Position + new Vector3(0f, 0f, 1.6f);
                    World.DrawMarker(MarkerType.Arrow, pos, Vector3.Zero, Vector3.Zero,
                        new Vector3(0.35f, 0.35f, 0.35f), Color.FromArgb(220, 0, 180, 255));
                }
            }
            catch (Exception ex) { PluginLog.Error("RainbowPaint: DrawShuffleMarkers", ex); }
        }
    }
}
