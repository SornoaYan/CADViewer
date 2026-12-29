using System.Numerics;
using Avalonia;
using CADViewer.Kernel;

namespace CADViewer.Renderer;

public sealed class SnapEngine
{
    private SnapPointData[] _points = [];

    public int Count => _points.Length;

    public void SetSnapPoints(SnapPointData[]? points)
    {
        _points = points ?? [];
    }

    public static bool IsKindEnabled(SnapKind kind, SnapMask mask) => kind switch
    {
        SnapKind.Vertex => mask.HasFlag(SnapMask.Vertex),
        SnapKind.EdgeMidpoint => mask.HasFlag(SnapMask.EdgeMidpoint),
        SnapKind.CircleCenter => mask.HasFlag(SnapMask.CircleCenter),
        SnapKind.FaceCenter => mask.HasFlag(SnapMask.FaceCenter),
        _ => false
    };

    public static int GetPriority(SnapKind kind) => kind switch
    {
        SnapKind.Vertex => 4,
        SnapKind.CircleCenter => 3,
        SnapKind.EdgeMidpoint => 2,
        SnapKind.FaceCenter => 1,
        _ => 0
    };

    public static string FormatSnapLabel(SnapKind kind) => kind switch
    {
        SnapKind.Vertex => "■ 顶点",
        SnapKind.CircleCenter => "◎ 圆心",
        SnapKind.EdgeMidpoint => "▲ 边中点",
        SnapKind.FaceCenter => "◆ 面中心",
        _ => "⊕ 落点"
    };

    public IEnumerable<SnapPointData> GetCandidates(int excludeNodeId, SnapMask mask, HashSet<int>? hiddenNodeIds)
    {
        if (mask == SnapMask.None) yield break;

        if (_points.Length == 0)
        {
            if (mask.HasFlag(SnapMask.CircleCenter) || mask.HasFlag(SnapMask.Vertex))
            {
                yield return new SnapPointData(SnapKind.CircleCenter, -1, 0, Vector3.Zero, Vector3.UnitZ);
            }
            yield break;
        }

        for (int i = 0; i < _points.Length; i++)
        {
            var pt = _points[i];
            if (pt.NodeId == excludeNodeId) continue;
            if (hiddenNodeIds != null && pt.NodeId > 0 && hiddenNodeIds.Contains(pt.NodeId)) continue;
            if (!IsKindEnabled(pt.Kind, mask)) continue;
            yield return pt;
        }
    }

    public SnapHit? QueryScreenSnap(
        Point mouseDip,
        Func<Vector3, (Point Screen, float Depth)?> project,
        int excludeNodeId,
        SnapMask mask,
        HashSet<int>? hiddenNodeIds,
        double radiusDip = 18.0)
    {
        if (mask == SnapMask.None) return null;

        SnapHit? best = null;
        double bestScore = double.PositiveInfinity;

        foreach (var pt in GetCandidates(excludeNodeId, mask, hiddenNodeIds))
        {
            var proj = project(pt.Position);
            if (!proj.HasValue) continue;

            double dist = double.Hypot(mouseDip.X - proj.Value.Screen.X, mouseDip.Y - proj.Value.Screen.Y);
            if (dist > radiusDip) continue;

            // Favor tighter cursor distance, higher CAD semantic priority, and nearer-to-camera depth
            double score = dist - GetPriority(pt.Kind) * 1.4 + proj.Value.Depth * 0.008;
            if (score < bestScore)
            {
                bestScore = score;
                best = new SnapHit(pt, proj.Value.Screen, dist, FormatSnapLabel(pt.Kind));
            }
        }

        return best;
    }

    public (float SnappedDelta, AxisSnapGuide Guide)? QueryAxisSnap(
        Vector3 origPivot,
        Vector3 axisDir,
        float rawDelta,
        Func<Vector3, (Point Screen, float Depth)?> project,
        int excludeNodeId,
        SnapMask mask,
        HashSet<int>? hiddenNodeIds,
        double thresholdDip = 14.0)
    {
        if (mask == SnapMask.None) return null;

        var rawWorld = origPivot + axisDir * rawDelta;
        var rawProj = project(rawWorld);
        if (!rawProj.HasValue) return null;

        double bestScore = double.PositiveInfinity;
        (float Delta, AxisSnapGuide Guide)? best = null;

        foreach (var pt in GetCandidates(excludeNodeId, mask, hiddenNodeIds))
        {
            float tSnap = Vector3.Dot(pt.Position - origPivot, axisDir);
            var candWorld = origPivot + axisDir * tSnap;
            var candProj = project(candWorld);
            if (!candProj.HasValue) continue;

            double dPx = double.Hypot(candProj.Value.Screen.X - rawProj.Value.Screen.X, candProj.Value.Screen.Y - rawProj.Value.Screen.Y);
            if (dPx > thresholdDip) continue;

            double score = dPx - GetPriority(pt.Kind) * 1.2;
            if (score < bestScore)
            {
                bestScore = score;
                var guide = new AxisSnapGuide(candWorld, pt.Position, pt, FormatSnapLabel(pt.Kind));
                best = (tSnap, guide);
            }
        }

        return best;
    }
}
