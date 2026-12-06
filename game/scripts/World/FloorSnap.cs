using Godot;

namespace Ashkarrow.World;

/// <summary>Finds the real floor under a point (terrain, slab, road, building floor, furniture top) by a ray cast
/// down through the solid world, so dropped items and loot piles rest on what is really there.</summary>
public static class FloorSnap
{
    /// <param name="up">How far above <paramref name="p"/> the ray starts (to find a floor just above a bad guess).</param>
    public static Vector3 Snap(Node from, Vector3 p, float up = 0.6f, float down = 3f)
    {
        if (!from.IsInsideTree() || from.GetViewport()?.World3D is not { } world) return p;
        var space = world.DirectSpaceState;
        var q = PhysicsRayQueryParameters3D.Create(p + Vector3.Up * up, p + Vector3.Down * down, WorldGen.LayerWorld);
        q.CollideWithAreas = false;
        var hit = space.IntersectRay(q);
        return hit.Count > 0 ? (Vector3)hit["position"] : p;
    }

    /// <summary>True when nothing solid (wall, floor, closed door) stands between the two points.</summary>
    public static bool Clear(Node from, Vector3 a, Vector3 b, float slack = 0.3f)
    {
        if (!from.IsInsideTree() || from.GetViewport()?.World3D is not { } world) return true;
        var q = PhysicsRayQueryParameters3D.Create(a, b, WorldGen.LayerWorld);
        q.CollideWithAreas = false;
        var hit = world.DirectSpaceState.IntersectRay(q);
        return hit.Count == 0 || ((Vector3)hit["position"]).DistanceTo(b) < slack;
    }
}
