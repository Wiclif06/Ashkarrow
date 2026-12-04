using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Ashkarrow.UI;
using Godot;

namespace Ashkarrow.Net;

/// <summary>Client side of the staff panel and of the drivable vehicles.</summary>
public partial class ClientGame
{
    StaffPanelUi _staff = null!;
    readonly Dictionary<int, Vehicle> _vehicles = new();
    readonly HashSet<int> _drivers = new();
    Vehicle? _driving;
    double _vehicleSend;

    public StaffPanelUi StaffScreen => _staff;
    public IReadOnlyDictionary<int, Vehicle> Vehicles => _vehicles;
    public Vehicle? Driving => _driving;

    void SetupStaff(Control root)
    {
        _staff = new StaffPanelUi
        {
            Send = d => ToServer(GameNet.MethodName.StaffRequest, JsonSerializer.Serialize(d)),
        };
        root.AddChild(_staff);
    }

    /// <summary>Chat lines the client handles itself. Returns true when consumed.</summary>
    bool LocalCommand(string text)
    {
        var cmd = text.TrimStart('/').Trim().ToLowerInvariant();
        if (cmd is "painelstaff" or "painel staff" or "staff")
        {
            ToServer(GameNet.MethodName.StaffRequest, "{\"a\":\"open\"}");
            return true;
        }
        return false;
    }

    public void OnStaffData(string json)
    {
        if (!_staff.IsOpen) _staff.Open();
        _staff.SetData(json);
    }

    // ------------------------------------------------------------------ vehicles

    public void OnVehicleSpawned(int id, string type, Vector3 pos, Quaternion rot, Color paint)
    {
        if (_vehicles.ContainsKey(id)) return;
        var v = Vehicle.Create(id, type, paint);
        v.SetNetState(pos, rot, Vector3.Zero, snap: true);
        v.Crashed = dv => ToServer(GameNet.MethodName.VehicleCrash, v.Id, dv);
        AddChild(v);
        v.GlobalPosition = pos;
        v.Quaternion = rot;
        _vehicles[id] = v;
    }

    public void OnVehicleDamage(int id, float damage)
    {
        if (_vehicles.TryGetValue(id, out var v)) v.SetDamage(damage);
    }

    public void OnVehicleRemoved(int id)
    {
        if (!_vehicles.Remove(id, out var v)) return;
        if (_driving == v) StopDriving();
        v.QueueFree();
    }

    public void OnVehicleDriver(int id, int peer)
    {
        if (!_vehicles.TryGetValue(id, out var v)) return;
        if (v.Driver != 0) _drivers.Remove(v.Driver);
        v.Driver = peer;
        if (peer != 0) _drivers.Add(peer);
        var me = Multiplayer.GetUniqueId();
        v.SetRider(peer == 0 ? null : peer == me ? _me?.Model : _models.GetValueOrDefault(peer), _looks.GetValueOrDefault(peer, ""));
        if (peer == me && _me is not null)
        {
            _driving = v;
            v.SetLocalDriver(true);
            _me.Seat = v.Seat;
            _hud.Notice(v.Spec.Kind == "heli"
                ? $"{v.Spec.Name}: o rotor leva alguns segundos para girar. Espaço sobe, Ctrl/C desce, W/S inclina para frente/trás, A/D gira, F sai (só no chão)."
                : $"{v.Spec.Name}: W/S acelera e freia, A/D vira, Espaço freio de mão, F para sair.");
        }
        else if (_driving == v) StopDriving();
    }

    void StopDriving()
    {
        if (_driving is not { } v) return;
        _driving = null;
        v.SetLocalDriver(false);
        if (_me is null) return;
        _me.Seat = null;
        // Step out on the driver's side, on whatever is there (road, kerb, roof of a car park).
        var side = v.GlobalPosition - v.GlobalBasis.X * (v.Spec.Width / 2 + 0.9f);
        var space = GetWorld3D().DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(side + Vector3.Up * 3, side + Vector3.Down * 6, Ashkarrow.World.WorldGen.LayerWorld, new Godot.Collections.Array<Rid> { v.GetRid() }));
        var ground = hit.Count > 0 ? (Vector3)hit["position"] : side with { Y = _world?.Height(side.X, side.Z) ?? side.Y };
        _me.Teleport(ground + Vector3.Up * 0.1f);
        // Final position of the car for everyone.
        ToServer(GameNet.MethodName.VehicleMove, v.Id, v.GlobalPosition, v.Quaternion, Vector3.Zero);
    }

    public void OnVehicleStates(int[] ids, float[] data)
    {
        for (var i = 0; i < ids.Length; i++)
        {
            if (!_vehicles.TryGetValue(ids[i], out var v) || v == _driving) continue;
            var o = i * 10;
            v.SetNetState(new Vector3(data[o], data[o + 1], data[o + 2]), new Quaternion(data[o + 3], data[o + 4], data[o + 5], data[o + 6]).Normalized(),
                new Vector3(data[o + 7], data[o + 8], data[o + 9]));
        }
    }

    /// <summary>Nearest car nobody drives, within reach of the door.</summary>
    Vehicle? NearVehicle() => _me is null ? null : _vehicles.Values.Where(v => v.Driver == 0)
        .Select(v => (v, d: v.GlobalPosition.DistanceTo(_me.GlobalPosition))).Where(x => x.d < Mathf.Max(5.5f, x.v.Spec.Length / 2 + 2f))
        .OrderBy(x => x.d).Select(x => x.v).FirstOrDefault();

    void ToggleVehicle()
    {
        if (_driving is { } d)
        {
            if (d.Spec.Kind == "heli" && d.AboveGround() > 1.6f) { _hud.Notice("Pouse o helicóptero antes de sair."); return; }
            ToServer(GameNet.MethodName.ExitVehicle);
            return;
        }
        if (NearVehicle() is { } v) ToServer(GameNet.MethodName.EnterVehicle, v.Id);
    }

    /// <summary>Called every frame: reports the car while driving, hides drivers, and offers the F prompt.</summary>
    void VehicleTick(double delta)
    {
        foreach (var (peer, o) in _others) o.Body.Visible = !_drivers.Contains(peer);
        if (_driving is { } v)
        {
            _vehicleSend -= delta;
            if (_vehicleSend <= 0)
            {
                _vehicleSend = 0.05;
                ToServer(GameNet.MethodName.VehicleMove, v.Id, v.GlobalPosition, v.Quaternion, v.LinearVelocity);
            }
            var state = v.Damage >= 1 ? "   ·   MOTOR MORTO" : v.Damage >= 0.5f ? "   ·   motor fumaçando" : "";
            _hud.SetPrompt(v.Spec.Kind == "heli" ? $"{v.Kmh:0} km/h   ·   {v.AboveGround():0} m de altura{state}   ·   [F] Sair" : $"{v.Kmh:0} km/h{state}   ·   [F] Sair");
        }
        else if (CanAct() && NearVehicle() is { } near && !_inv.IsOpen)
            _hud.SetPrompt($"[F] {(near.Spec.Kind == "heli" ? "Pilotar" : "Dirigir")} {near.Spec.Name.ToLowerInvariant()}{(near.Damage >= 0.5f ? "   ·   danificado: use um kit de reparo" : "")}");
    }

    /// <summary>Test hooks.</summary>
    public void DebugToggleVehicle() => ToggleVehicle();
    public void DebugStaff(string json) => ToServer(GameNet.MethodName.StaffRequest, json);
}
