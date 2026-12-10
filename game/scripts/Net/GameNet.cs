using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Single RPC endpoint present at the same path on every peer. Client→server calls are forwarded to
/// <see cref="ServerGame"/> (only on the authoritative server); server→client calls go to <see cref="ClientGame"/>.
/// All RPCs allow local calls so the host (listen server) works exactly like a remote client.
/// </summary>
public partial class GameNet : Node
{
    public const int Port = 7777;
    public ServerGame? Server { get; set; }
    public ClientGame? Client { get; set; }

    int Sender()
    {
        var s = Multiplayer.GetRemoteSenderId();
        return s == 0 ? Multiplayer.GetUniqueId() : s;
    }

    // ---------------------------------------------------------------- client → server
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void Hello(string token, string model, string name) => Server?.OnHello(Sender(), token, model, name);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    public void Move(Vector3 pos, float yaw, float pitch, int flags) => Server?.OnMove(Sender(), pos, yaw, pitch, flags);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void Fire(Vector3 origin, Vector3 dir) => Server?.OnFire(Sender(), origin, dir);

    /// <summary>A shot with the client's own judgement of which infected it struck (-1 none), where and on what part.</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void FireSeen(Vector3 origin, Vector3 dir, int zombie, Vector3 at, int zone) => Server?.OnFire(Sender(), origin, dir, zombie, at, zone);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void Reload() => Server?.OnReload(Sender());

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void UseItem(string itemId) => Server?.OnUseItem(Sender(), itemId);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void Equip(string itemId) => Server?.OnEquip(Sender(), itemId);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void OpenContainer(string containerId) => Server?.OnOpenContainer(Sender(), containerId);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void TakeItem(string containerId, string itemId) => Server?.OnTake(Sender(), containerId, itemId);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void PutItem(string containerId, string itemId) => Server?.OnPut(Sender(), containerId, itemId);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void PickUp(string containerId) => Server?.OnPickUp(Sender(), containerId);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void PickUpItem(string containerId, string itemId, bool wear) => Server?.OnPickUpItem(Sender(), containerId, itemId, wear);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void SetWorn(string itemId, bool on) => Server?.OnSetWorn(Sender(), itemId, on);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void MoveToCompartment(string itemId, string compartment) => Server?.OnMoveToCompartment(Sender(), itemId, compartment);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void DropItem(string itemId) => Server?.OnDrop(Sender(), itemId);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void GroundAdded(string containerId, Vector3 pos, string itemId, string itemName) => Client?.OnGroundAdded(containerId, pos, itemId, itemName);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void ToggleDoor(int doorId) => Server?.OnToggleDoor(Sender(), doorId);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void DoorState(int doorId, bool open) => Client?.OnDoorState(doorId, open);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Shark(int phase, Vector3 at) => Client?.OnShark(phase, at);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void GlassCracked(int windowId, Vector3 at, Vector3 dir) => Client?.OnGlassCracked(windowId, at, dir);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void GlassBroken(int windowId, Vector3 at, Vector3 dir) => Client?.OnGlassBroken(windowId, at, dir, true);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void UseStructure(string kind, string id, string arg) => Server?.OnUseStructure(Sender(), kind, id, arg);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Structures(string json) => Client?.OnStructures(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void BaseDoor(int id, bool open) => Client?.OnBaseDoor(id, open);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void ChestState(string id, bool open) => Client?.OnChestState(id, open);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Charges(string json) => Client?.OnCharges(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void BaseBreach(int baseId, string cell) => Client?.OnBaseBreach(baseId, cell);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void CodePrompt(int baseId, string title) => Client?.OnCodePrompt(baseId, title);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void RequestRespawn() => Server?.OnRespawn(Sender());

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void TraderOpen() => Server?.OnTraderOpen(Sender());

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void TraderSell(string itemId, int quantity) => Server?.OnTraderSell(Sender(), itemId, quantity);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void TraderBuy(string definitionId) => Server?.OnTraderBuy(Sender(), definitionId);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void Chat(string text) => Server?.OnChat(Sender(), text);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void StaffRequest(string json) => Server?.OnStaff(Sender(), json);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void EnterVehicle(int id) => Server?.OnEnterVehicle(Sender(), id);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void ExitVehicle() => Server?.OnExitVehicle(Sender());

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void VehicleCrash(int id, float dv) => Server?.OnVehicleCrash(Sender(), id, dv);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    public void VehicleMove(int id, Vector3 pos, Quaternion rot, Vector3 vel) => Server?.OnVehicleMove(Sender(), id, pos, rot, vel);

    // ---------------------------------------------------------------- server → client
    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Welcome(string json) => Client?.OnWelcome(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Rejected(string reason) => Client?.OnRejected(reason);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void PlayerInfo(int peer, string name, string model) => Client?.OnPlayerInfo(peer, name, model);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void PlayerWeapon(int peer, string weaponId) => Client?.OnPlayerWeapon(peer, weaponId);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void PlayerLook(int peer, string look) => Client?.OnPlayerLook(peer, look);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void PlayerLeft(int peer) => Client?.OnPlayerLeft(peer);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    public void Players(int[] ids, float[] data) => Client?.OnPlayers(ids, data);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    public void Zombies(int[] ids, float[] data) => Client?.OnZombies(ids, data);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void PrivateState(string json) => Client?.OnPrivateState(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Inventory(string json) => Client?.OnInventory(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void ContainerContents(string json) => Client?.OnContainer(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void LootState(string containerId, string itemId, string itemName) => Client?.OnLootState(containerId, itemId, itemName);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void CorpseAdded(string containerId, Vector3 pos, string name, string model) => Client?.OnCorpseAdded(containerId, pos, name, model);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void CorpseRemoved(string containerId) => Client?.OnCorpseRemoved(containerId);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
    public void Effect(int kind, Vector3 a, Vector3 b) => Client?.OnEffect(kind, a, b);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Hurt(float amount, Vector3 from) => Client?.OnHurt(amount, from);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Died(string cause) => Client?.OnDied(cause);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Respawned(Vector3 pos) => Client?.OnRespawned(pos);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Notice(string text) => Client?.OnNotice(text);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Clock(float hour, string weather) => Client?.OnClock(hour, weather);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Correct(Vector3 pos) => Client?.OnCorrect(pos);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void ChatMessage(string from, string text) => Client?.OnChat(from, text);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void ConsumeStart(string def, float seconds) => Client?.OnConsumeStart(def, seconds);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Announcement(string from, string text) => Client?.OnAnnouncement(from, text);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void TraderData(string json) => Client?.OnTraderData(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Kicked(string reason) => Client?.OnRejected(reason);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void StaffData(string json) => Client?.OnStaffData(json);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void VehicleSpawned(int id, string type, Vector3 pos, Quaternion rot, Color paint) => Client?.OnVehicleSpawned(id, type, pos, rot, paint);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void VehicleRemoved(int id) => Client?.OnVehicleRemoved(id);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void VehicleDriver(int id, int peer) => Client?.OnVehicleDriver(id, peer);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void VehicleDamage(int id, float damage) => Client?.OnVehicleDamage(id, damage);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void VehicleBurnt(int id) => Client?.OnVehicleBurnt(id);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void VehicleFuel(int id, float litres) => Client?.OnVehicleFuel(id, litres);

    /// <summary>kind 0 LPG bottle, 1 propane, 2 fuel pump (index = explosive id), 3 vehicle (index = vehicle id).</summary>
    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void Explode(int kind, Vector3 pos, int index) => Client?.OnExplode(kind, pos, index);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void ExplosiveRestored(int index) => Client?.OnExplosiveRestored(index);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true)]
    public void ExplosivesGone(int[] ids) => Client?.OnExplosivesGone(ids);

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    public void VehicleStates(int[] ids, float[] data) => Client?.OnVehicleStates(ids, data);
}
