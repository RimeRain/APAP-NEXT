using System;

namespace ApapNext.Games.AzurPromilia;

public readonly record struct SteeringCommand(
    bool Arrived,
    double Distance,
    double TurnDeltaRad,
    bool MoveForward);

public static class MinimapSteering
{
    public static SteeringCommand Compute(
        double currentX,
        double currentY,
        double currentHeadingRad,
        double targetX,
        double targetY,
        double arrivalRadius = 2.0,
        double moveForwardAngleLimitRad = 0.65)
    {
        var dx = targetX - currentX;
        var dy = targetY - currentY;
        var dist = double.Hypot(dx, dy);
        if (dist <= arrivalRadius)
            return new SteeringCommand(true, dist, 0.0, false);

        var desiredHeading = Math.Atan2(dy, dx);
        var delta = WrapAngle(desiredHeading - currentHeadingRad);
        var moveForward = Math.Abs(delta) <= moveForwardAngleLimitRad;
        return new SteeringCommand(false, dist, delta, moveForward);
    }

    public static double WrapAngle(double rad)
    {
        while (rad > Math.PI) rad -= 2.0 * Math.PI;
        while (rad < -Math.PI) rad += 2.0 * Math.PI;
        return rad;
    }
}
