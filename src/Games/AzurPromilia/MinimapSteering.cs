using System;

namespace ApapNext.Games.AzurPromilia;

public readonly record struct SteeringCommand(
    bool Arrived,
    double Distance,
    double TurnDeltaRad,
    bool MoveForward);

public static class MinimapSteering
{
    public const double DefaultDeadbandRad = 2.0 * Math.PI / 180.0;

    public static SteeringCommand Compute(
        double currentX,
        double currentY,
        double currentHeadingRad,
        double targetX,
        double targetY,
        double arrivalRadius = 12.0,
        double moveForwardAngleLimitRad = Math.PI)
    {
        var dx = targetX - currentX;
        var dy = targetY - currentY;
        var dist = double.Hypot(dx, dy);
        if (dist <= arrivalRadius)
            return new SteeringCommand(true, dist, 0.0, false);

        var desiredHeading = Math.Atan2(dy, dx);
        var delta = WrapAngle(desiredHeading - currentHeadingRad);
        if (Math.Abs(delta) <= DefaultDeadbandRad)
            delta = 0.0;
        var moveForward = Math.Abs(delta) <= moveForwardAngleLimitRad;
        return new SteeringCommand(false, dist, delta, moveForward);
    }

    /// <summary>
    /// Leg-following lookahead guidance: merges smoothly onto the start->target corridor
    /// before converging on the waypoint, preventing wide orbiting on cross-track offsets.
    /// </summary>
    public static SteeringCommand ComputeAlongLeg(
        double currentX,
        double currentY,
        double currentHeadingRad,
        double startX,
        double startY,
        double targetX,
        double targetY,
        double arrivalRadius = 12.0,
        double lookaheadDistance = 45.0)
    {
        var distToTarget = double.Hypot(targetX - currentX, targetY - currentY);
        if (distToTarget <= arrivalRadius)
            return new SteeringCommand(true, distToTarget, 0.0, false);

        var legDx = targetX - startX;
        var legDy = targetY - startY;
        var legLen = double.Hypot(legDx, legDy);
        if (legLen < 1e-3 || distToTarget <= lookaheadDistance)
            return Compute(currentX, currentY, currentHeadingRad, targetX, targetY, arrivalRadius);

        var ux = legDx / legLen;
        var uy = legDy / legLen;
        var proj = Math.Clamp((currentX - startX) * ux + (currentY - startY) * uy, 0.0, legLen);
        var aimDist = Math.Min(legLen, proj + lookaheadDistance);
        var aimX = startX + ux * aimDist;
        var aimY = startY + uy * aimDist;

        var desiredHeading = Math.Atan2(aimY - currentY, aimX - currentX);
        var delta = WrapAngle(desiredHeading - currentHeadingRad);
        if (Math.Abs(delta) <= DefaultDeadbandRad)
            delta = 0.0;
        return new SteeringCommand(false, distToTarget, delta, true);
    }

    public static double WrapAngle(double rad)
    {
        while (rad > Math.PI) rad -= 2.0 * Math.PI;
        while (rad < -Math.PI) rad += 2.0 * Math.PI;
        return rad;
    }
}
