using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.World;

namespace SpaceSurvival.Creatures.Physics;

public class CreatureForceManager
{
    /// <summary>
    /// Applies anisotropic fluid surface drag to cell accelerations before integration.
    /// </summary>
    public void ApplyFluidDrag(CellDataStore cells, int cellCount, float globalDragMultiplier)
    {
        if (cellCount == 0) return;

        Parallel.For(0, cellCount, i =>
        {
            if (!cells.IsSurfaceCell[i] || cells.InvMass[i] <= 0f) return;

            Vector2 vel = cells.Velocity[i];
            float speed = vel.Length();
            if (speed <= 0.0001f) return;

            Vector2 vDir = vel / speed;
            Vector2 facing = cells.Orientation[i];

            float dot = facing.Dot(vDir);
            float parallelness = Mathf.Abs(dot);
            float perpendicularness = Mathf.Sqrt(Mathf.Max(0f, 1.0f - dot * dot));

            CellTypeProperties props = CellProperties.Properties[cells.Type[i]];
            float totalDragCoeff = (props.DragPerpendicular * perpendicularness)
                                   + (props.DragParallel * parallelness);

            Vector2 dragForce = -vDir * (totalDragCoeff * speed) * globalDragMultiplier;
            cells.Acceleration[i] += dragForce * cells.InvMass[i];
        });
    }

    /// <summary>
    /// XPBD position-based SDF wall solver with proximity cushioning and elastic restitution.
    /// Adjusts PreviousPosition alongside Position so DeriveVelocitySIMD yields the exact post-collision velocity.
    /// </summary>
    public void ResolveSDFWallCollisionsXPBD(CellDataStore cells, int cellCount, WorldSDFData sdf,
        float tileSize, float subDelta)
    {
        if (cellCount == 0 || subDelta <= 0.00001f) return;

        const float restitution = 0.25f;

        Parallel.For(0, cellCount, i =>
        {
            if (cells.InvMass[i] <= 0f) return;

            Vector2 pos = cells.Position[i];
            float radius = cells.Radius[i];
            float distanceInPixels = sdf.GetInterpolatedDistance(pos, tileSize);

            // Cushion zone: 2.5x cell radius
            float cushionRadius = radius * 2.5f;
            float cushionOverlap = cushionRadius - distanceInPixels;
            if (cushionOverlap <= 0f) return;

            Vector2 normal = sdf.GetInterpolatedGradient(pos, tileSize);
            if (normal.LengthSquared() < 0.0001f) normal = Vector2.Up;

            Vector2 vPre = (pos - cells.PreviousPosition[i]) / subDelta;
            float normalVel = vPre.Dot(normal);

            float physicalOverlap = radius - distanceInPixels;
            if (physicalOverlap > 0f)
            {
                Vector2 newPos = pos + normal * physicalOverlap;
                cells.Position[i] = newPos;

                Vector2 vPost = normalVel < 0f
                    ? vPre - normal * ((1.0f + restitution) * normalVel)
                    : vPre;

                cells.PreviousPosition[i] = newPos - vPost * subDelta;
            }
            else if (normalVel < 0f)
            {
                float cushionFactor = Mathf.Clamp(cushionOverlap / cushionRadius, 0f, 1f);
                Vector2 vPost = vPre - normal * (normalVel * cushionFactor * 0.35f);
                cells.PreviousPosition[i] = pos - vPost * subDelta;
            }
        });
    }
}