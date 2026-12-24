using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 campaign 真值引擎的输入操作应用部分。</summary>
internal sealed partial class FixedCampaignOracle
{
    private void Apply(ModelOp op)
    {
        switch (op.Kind)
        {
            case "ImportStatic":
            case "UnloadStatic":
            {
                bool changed = op.Kind == "ImportStatic" ? staticPackages.Add(op.Key) : staticPackages.Remove(op.Key);
                if (!changed)
                {
                    throw new MotionAssertionException("MOTION.TRUTH.STATIC", "invalid fixture lifecycle: " + op.Key);
                }
                break;
            }

            case "RegisterObserver":
            {
                observers[op.ObserverKey] = new ModelObserver(op.ObserverKey, op.View);
                break;
            }

            case "Create":
            {
                ModelEntity entity = new ModelEntity(op.Key, op.Position, op.Shape);
                entity.Route = TruthGeometry.RouteOf(entity.Coverage, fineLimit, coarseLimit, coarseRatio);
                entities[op.Key] = entity;
                entityList.Add(entity);
                break;
            }

            case "SetMotion":
            {
                ModelEntity entity = entities[op.Key];
                entity.HasPlan = true;
                entity.Plan = op.Plan;
                ClearEvidence(entity);
                IssueAttempt(entity);
                break;
            }

            case "SetPosition":
            {
                SetPosition(entities[op.Key], op.Position, nowTick);
                break;
            }

            case "SetOrientation":
            {
                ModelEntity entity = entities[op.Key];
                entity.PoseVersion++;
                entity.Orientation = op.Orientation;
                entity.HasPlan = false;
                ClearEvidence(entity);
                ApplyActualAtCurrent(entity);
                break;
            }

            case "SetShape":
            {
                ModelEntity entity = entities[op.Key];
                entity.ShapeVersion++;
                entity.Shape = op.Shape;
                entity.HasPlan = false;
                ClearEvidence(entity);
                ApplyActualAtCurrent(entity);
                break;
            }

            case "InvalidateMotion":
            {
                ModelEntity entity = entities[op.Key];
                entity.HasPlan = false;
                ClearEvidence(entity);
                ApplyActualAtCurrent(entity);
                break;
            }

            case "Remove":
            {
                ModelEntity entity = entities[op.Key];
                entity.Present = false;
                entity.HasPlan = false;
                ClearEvidence(entity);
                entity.G = new HashSet<GridCell>();
                entity.Coverage = new HashSet<GridCell>();
                entity.Route = "None";
                break;
            }

            case "UpdateLayerCoverage":
            {
                ModelEntity? entity;
                if (!entities.TryGetValue(op.Key, out entity) || entity == null || !entity.Present)
                {
                    break;
                }

                HashSet<GridCell> coverage = new HashSet<GridCell>();
                for (int index = 0; index < op.Cells.Length; index++)
                {
                    coverage.Add(new GridCell(op.Cells[index].X, op.Cells[index].Z));
                }

                entity.Coverage = coverage;
                entity.Route = TruthGeometry.RouteOf(coverage, fineLimit, coarseLimit, coarseRatio);
                break;
            }

            case "StageSetPosition":
            {
                SetPosition(entities[op.Key], op.Position, nowTick);
                break;
            }

            case "StageObserverUpdate":
            {
                observers[op.ObserverKey] = new ModelObserver(op.ObserverKey, op.View);
                break;
            }

            default:
            {
                throw new MotionAssertionException("MOTION.TRUTH.OP", "unknown model op " + op.Kind);
            }
        }
    }

    private void SetPosition(ModelEntity entity, Position position, long tick)
    {
        entity.PoseVersion++;
        bool withinWindow = entity.HasCert && tick < entity.Expires && IsOnPath(entity, position, tick);
        if (withinWindow)
        {
            entity.X = position.X;
            entity.Y = position.Y;
            entity.Z = position.Z;
            poseOnlyCount++;
            return;
        }

        bool keepMotion = entity.HasCert && tick < entity.Plan.ValidUntilTick && IsOnPath(entity, position, tick);
        entity.X = position.X;
        entity.Y = position.Y;
        entity.Z = position.Z;
        if (!keepMotion)
        {
            entity.HasPlan = false;
        }

        ApplyActualAtCurrent(entity);
        if (keepMotion)
        {
            IssueAttempt(entity);
        }
        else
        {
            ClearEvidence(entity);
        }
    }
}
