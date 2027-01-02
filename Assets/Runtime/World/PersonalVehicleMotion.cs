using UnityEngine;

namespace FFOne.World
{
    /// <summary>Primary cnAvatarThirdPersonMove.UpdateVehicleAcceleration/Coasting horizontal state.</summary>
    public sealed class PersonalVehicleMotion
    {
        public Vector3 Momentum { get; private set; }
        internal float Heading { get; private set; }
        internal Vector3 GroundNormal { get; private set; } = Vector3.up;
        const float OvershootPeak = .1f, RecoveryTime = .15f;
        float directionalSpeedCap;
        float lastMultiplier = 1;
        bool rollingBack, reversing, brakeHeld, reverseEngaged;
        float penaltyRemaining;
        float turnAngle, turnSeconds, releaseHeading, overshoot, overshootAge, steering;
        float turnLimit = 1;
        float reflectionOffset;
        Vector3 wallNormal;
        readonly WorldCastBuffer bodyHits = new();
        Collider[] turnHits = new Collider[8];
        BoxCollider body;
        bool canJump;

        internal float Travel => Momentum.sqrMagnitude <= .0001f ? 0 :
            (rollingBack ? Vector3.Dot(Momentum, Forward(Heading)) < 0 : reversing) ? -1 : 1;

        internal float Facing(float current, MotionProfile profile, float delta, CharacterController motor = null)
        {
            // cnAvatarAnimation.UpdateTurn sweeps a 90-degree board pose twice
            // per second. Thrust uses the requested heading from the first frame.
            float target = profile.Get(MotionField.InstantTurn, 0) <= 0 ? Heading :
                Mathf.MoveTowardsAngle(current, Heading, 180f * delta);
            if (!motor || !profile.Wheeled || !body || !body.enabled) return target;
            float angle = Mathf.DeltaAngle(current, target);
            if (Mathf.Abs(angle) < .001f) return target;
            // Turning in place also sweeps the corners. Never accumulate an
            // invisible steering angle while the chassis is up against a wall.
            int steps = Mathf.CeilToInt(Mathf.Abs(angle) / 5);
            for (int i = 0; i < steps; i++)
            {
                float next = current + angle / steps;
                if (!CanTurn(motor, current, next))
                {
                    turnAngle = overshoot = 0;
                    return Heading = Mathf.Repeat(current, 360);
                }
                current = next;
            }
            return target;
        }

        internal void ReleaseBody()
        {
            if (body && body.enabled) body.enabled = false;
        }

        internal void FitBody(CharacterController motor, Transform chassis, Bounds model, float riderHeight, bool allowJump)
        {
            // ComputePenetration needs an active PhysX shape. Exclude every
            // collision pair so the query box cannot push or trigger anything.
            if (!body || body.gameObject != motor.gameObject)
            {
                ReleaseBody();
                body = motor.gameObject.AddComponent<BoxCollider>();
                body.isTrigger = true;
                body.excludeLayers = ~0;
            }
            canJump = allowJump;
            // The socket follows the right foot. Move the model centre into
            // rider space without inflating the footprint as the rider turns.
            model.center = motor.transform.InverseTransformPoint(chassis.TransformPoint(model.center));
            float bottom = motor.stepOffset + motor.skinWidth;
            float top = Mathf.Max(motor.height, Mathf.Max(model.max.y, riderHeight));
            float diameter = motor.radius * 2;
            body.size = new Vector3(Mathf.Max(diameter, model.size.x), top - bottom, Mathf.Max(diameter, model.size.z));
            body.center = new Vector3(model.center.x, (top + bottom) * .5f, model.center.z);
            if (!body.enabled) body.enabled = true;
        }

        bool CanTurn(CharacterController motor, float current, float next)
        {
            var position = motor.transform.position;
            var rotation = Quaternion.Euler(0, next, 0);
            var center = position + rotation * body.center;
            int count;
            while ((count = Physics.OverlapBoxNonAlloc(center, body.size * .5f, turnHits, rotation,
                ~(1 << 31), QueryTriggerInteraction.Ignore)) == turnHits.Length)
                System.Array.Resize(ref turnHits, turnHits.Length * 2);
            float minUp = Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad);
            for (int i = 0; i < count; i++)
            {
                var obstacle = turnHits[i];
                if (obstacle.transform.IsChildOf(motor.transform) || Physics.GetIgnoreCollision(motor, obstacle)) continue;
                var pose = obstacle.transform;
                if (!Physics.ComputePenetration(body, position, rotation, obstacle, pose.position, pose.rotation,
                    out var normal, out float depth) || Mathf.Abs(normal.y) >= minUp) continue;
                // Allow steering out of an overlap present at mount time.
                if (!Physics.ComputePenetration(body, position, Quaternion.Euler(0, current, 0),
                    obstacle, pose.position, pose.rotation, out _, out float previous) || depth > previous) return false;
            }
            return true;
        }

        internal CollisionFlags SweepBody(CharacterController motor, ref Vector3 displacement)
        {
            if (!body || !body.enabled) return CollisionFlags.None;
            var player = motor.transform;
            var center = player.position + player.rotation * body.center;
            float minUp = Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad);
            var flags = CollisionFlags.None;
            // Keep the capsule in charge of support, walking up steps and slopes.
            // A blocked bumper must not cancel gravity or a jump off the wall.
            var horizontal = new Vector3(displacement.x, 0, displacement.z);
            float length = horizontal.magnitude;
            if (length > .00001f)
            {
                var direction = horizontal / length;
                float nearest = length + motor.skinWidth;
                RaycastHit contact = default;
                Vector3 normal = default;
                foreach (var hit in bodyHits.Box(center, body.size * .5f, player.rotation, direction, nearest))
                {
                    if (hit.distance >= nearest || hit.collider.transform.IsChildOf(player) ||
                        Physics.GetIgnoreCollision(motor, hit.collider)) continue;
                    var n = hit.normal;
                    // A cast beginning inside an obstacle reports -direction
                    // for both entry and exit. Recover the actual separating axis.
                    if (hit.distance == 0 && !Physics.ComputePenetration(body, player.position, player.rotation,
                        hit.collider, hit.collider.transform.position, hit.collider.transform.rotation, out n, out _)) continue;
                    if (Mathf.Abs(n.y) >= minUp || Vector3.Dot(n, direction) >= -.0001f) continue;
                    nearest = hit.distance;
                    normal = n;
                    contact = hit;
                }
                if (contact.collider)
                {
                    float travel = Mathf.Max(0, nearest - motor.skinWidth);
                    displacement.x = direction.x * travel;
                    displacement.z = direction.z * travel;
                    flags |= CollisionFlags.Sides;
                    ConsiderWall(motor, contact.collider, contact.distance > 0 ? contact.point : center, normal, canJump);
                }
            }
            if (displacement.y > 0)
            {
                center += new Vector3(displacement.x, 0, displacement.z);
                foreach (var hit in bodyHits.Box(center, body.size * .5f, player.rotation, Vector3.up,
                    displacement.y + motor.skinWidth))
                {
                    if (hit.distance <= 0 || hit.normal.y > -minUp || hit.collider.transform.IsChildOf(player) ||
                        Physics.GetIgnoreCollision(motor, hit.collider)) continue;
                    displacement.y = Mathf.Min(displacement.y, Mathf.Max(0, hit.distance - motor.skinWidth));
                    flags |= CollisionFlags.Above;
                }
            }
            return flags;
        }

        internal static float Grade(Vector3 normal, Vector3 heading)
        {
            // The component of the surface normal along travel points downhill.
            // A cross-slope has no effect; the cap is reached at 45 degrees.
            float grade = normal.y > .001f
                ? Mathf.Atan2(Vector3.Dot(normal, heading), normal.y) * Mathf.Rad2Deg : 0;
            return Mathf.Clamp(grade / 45, -1, 1);
        }
        public void Reset(Vector3 velocity = default, float heading = 0, bool keepHeading = false)
        {
            // VehicleToggle carries the rider's movement into vehicleMomentum.
            Momentum = new Vector3(velocity.x, 0, velocity.z);
            Heading = !keepHeading && Momentum.sqrMagnitude > .0001f ? Yaw(Momentum) : heading;
            GroundNormal = Vector3.up;
            directionalSpeedCap = 0;
            lastMultiplier = 1;
            rollingBack = reversing = brakeHeld = reverseEngaged = false;
            penaltyRemaining = 0;
            turnAngle = turnSeconds = overshoot = steering = 0;
            turnLimit = 1;
            reflectionOffset = 0;
            wallNormal = default;
        }

        internal void ConsiderWall(CharacterController motor, Collider obstacle, Vector3 point, Vector3 normal, bool canJump)
        {
            float minUp = Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad);
            if (normal.y >= minUp || normal.y <= -minUp) return;
            normal.y = 0;
            normal.Normalize();
            if (Vector3.Dot(Momentum, normal) >= Vector3.Dot(Momentum, wallNormal)) return;

            // Test the local lip, not the bounds of an entire building or terrain tile.
            // A jumpable ledge must still allow the rider to jump onto it.
            float reach = canJump ? NativePlayerMotor.JumpSpeed * NativePlayerMotor.JumpSpeed /
                (2 * NativePlayerMotor.Gravity) : motor.stepOffset;
            float foot = motor.transform.TransformPoint(motor.center).y - motor.height * .5f;
            var above = point - normal * motor.skinWidth;
            above.y = foot + reach + motor.skinWidth;
            if (obstacle.Raycast(new Ray(above, Vector3.down), out var top, reach + motor.skinWidth) &&
                top.normal.y >= minUp && top.point.y >= point.y - motor.skinWidth) return;
            wallNormal = normal;
        }

        internal bool ResolveImpact(MotionProfile profile)
        {
            if (wallNormal == Vector3.zero) return false;
            var normal = wallNormal;
            wallNormal = default;
            rollingBack = reversing = reverseEngaged = false;
            penaltyRemaining = profile.Get(MotionField.PostCollisionDuration, 0);
            turnAngle = turnSeconds = overshoot = steering = 0;
            turnLimit = 1;
            reflectionOffset = 0;
            var reaction = profile.CollisionReaction;
            if (reaction is VehicleCollisionReaction.Stop or VehicleCollisionReaction.Dismount)
            {
                Momentum = Vector3.zero;
                return true;
            }

            var reflected = Vector3.Reflect(Momentum, normal);
            float heading = Yaw(reflected);
            if (reaction == VehicleCollisionReaction.ReflectAndTurn) Heading = Mathf.Repeat(heading, 360);
            else if (!profile.Wheeled) reflectionOffset = Mathf.DeltaAngle(Heading, heading);
            Momentum = reflected * ((100 - profile.Get(MotionField.CollisionPenalty, 0)) / 100);
            return true;
        }

        static float Yaw(Vector3 direction) => Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        static Vector3 Forward(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(radians), 0, Mathf.Cos(radians));
        }

        float SteeringAngle(float side, float pedal, float cameraYaw, float ratedSpeed, float delta, bool instant)
        {
            if (side == 0 || ratedSpeed <= 0) return 0;
            if (instant)
                return Mathf.DeltaAngle(Heading, cameraYaw + Mathf.Atan2(side, Mathf.Abs(pedal)) * Mathf.Rad2Deg);
            float fraction = Momentum.sqrMagnitude == 0 ? 1 : Momentum.magnitude / ratedSpeed;
            return 135 * delta * Mathf.Clamp(fraction * side, -1, 1);
        }

        // Accumulate the actual sweep, including turns across north. A snap can
        // reach its target long before the stick or key is released.
        void UpdateTurn(float turn, bool held, float delta, VehicleMotionType type)
        {
            if (held || type is not (VehicleMotionType.Car or VehicleMotionType.Scooter))
            {
                Heading = Mathf.Repeat(Heading + turn, 360);
                turnAngle = !held ? 0 : turn * turnAngle < 0 ? turn : turnAngle + turn;
                overshoot = 0;
                return;
            }
            if (turnAngle != 0)
            {
                float angle = Mathf.Abs(turnAngle);
                if (angle > 45)
                {
                    float extra = type == VehicleMotionType.Car
                        ? Mathf.Min(15, 5 + Mathf.Floor(angle / 15))
                        : Mathf.Min(8, 3 + Mathf.Floor(angle / 30));
                    releaseHeading = Heading;
                    overshoot = Mathf.Sign(turnAngle) * extra;
                    overshootAge = 0;
                }
                turnAngle = 0;
            }
            if (overshoot == 0) return;
            // Drive the tyre course and model from the same heading. Recover
            // relative to the release angle to avoid accumulating steering drift.
            overshootAge += delta;
            float phase = overshootAge < OvershootPeak ? overshootAge / OvershootPeak
                : 1 - (overshootAge - OvershootPeak) / RecoveryTime;
            Heading = Mathf.Repeat(releaseHeading + overshoot * Mathf.SmoothStep(0, 1, phase), 360);
            if (phase <= 0) overshoot = 0;
        }

        float TurnSpeedFactor(float loss, float delta)
        {
            // Spread the loss over each full second, including a 100% setting.
            // Dividing consecutive fractions avoids compounding at the frame rate.
            float before = 1 - turnSeconds * loss;
            turnSeconds += delta;
            int seconds = Mathf.FloorToInt(turnSeconds);
            turnSeconds -= seconds;
            return Mathf.Pow(1 - loss, seconds) * (1 - turnSeconds * loss) / before;
        }

        float AccelerationTime(float delta, MotionProfile profile)
        {
            // Count coasting and braking too. If the timer ends mid-frame, only
            // the affected fraction loses thrust, even at a 100% penalty.
            float affected = Mathf.Min(penaltyRemaining, delta);
            penaltyRemaining -= affected;
            return delta - affected * (profile.Get(MotionField.PostCollisionPenalty, 0) / 100f);
        }

        float GripResponse(MotionProfile profile, float turn, float gas, float ratedSpeed, float delta)
        {
            float slip = profile.Get(MotionField.Drift, 0) / 100f;
            if (profile.Wheeled)
            {
                // Tyres regain traction even after a sideways impact. Under
                // power, faster corners leave the course further behind the nose.
                float fraction = ratedSpeed > 0 ? Mathf.Clamp01(Momentum.magnitude / ratedSpeed) : 0;
                float power = turn == 0 ? 0 : Mathf.Clamp01(gas) * fraction;
                float grip = Mathf.Lerp(24, 4, slip) / (1 + 4 * power);
                return 1 - Mathf.Exp(-grip * delta);
            }
            return slip <= 0 ? 1 : 1 - Mathf.Exp(-8 * delta * (1 - slip) / slip);
        }

        internal Vector3 Drive(float side, float pedal, float cameraYaw, float speed, bool grounded, float delta,
            Vector3 normal, bool jumping, bool egg, float uphillPenalty, float rollbackAcceleration,
            MotionProfile profile, bool rough, float ratedSpeed = 0)
        {
            wallNormal = default;
            bool supported = grounded && !jumping;
            float angle = profile.Get(MotionField.SlopeAngle, 0);
            GroundNormal = supported && Vector3.Angle(normal, Vector3.up) + .0001f >= angle ? normal : Vector3.up;
            bool steer = supported || profile.Get(MotionField.AirSteering, 1) > 0;
            bool stopped = Momentum.sqrMagnitude == 0;
            var type = profile.VehicleType;
            bool wheeled = profile.Wheeled;
            bool instant = profile.Get(MotionField.InstantTurn, 0) > 0;
            // A press that began in motion stays a brake through the stop.
            // Only a new press at rest can engage the reverse gear.
            if (pedal >= 0) reverseEngaged = false;
            else if (!brakeHeld) reverseEngaged = stopped && steer;
            brakeHeld = pedal < 0;
            if (stopped)
            {
                reflectionOffset = 0;
                reversing = reverseEngaged;
                if (steer && !rollingBack && pedal > 0 && !wheeled)
                    Heading = cameraYaw;
            }
            bool braking = brakeHeld && !reverseEngaged || !stopped && pedal > 0 && reversing;
            if (ratedSpeed <= 0) ratedSpeed = speed;
            float input = steer ? side : 0;
            if (!instant && input != 0 && wheeled)
            {
                // Integrate over the ramp and the remainder of this frame at full lock.
                float duration = type == VehicleMotionType.Car ? .35f : .22f;
                float ramp = Mathf.Min(delta, Mathf.Abs(input - steering) * duration);
                float next = Mathf.MoveTowards(steering, input, delta / duration);
                // Avoid keeping a tiny residual after an integral number of steps.
                if (Mathf.Abs(next - input) < .000001f) next = input;
                if (delta > 0) input = next + (steering - next) * (.5f * ramp / delta);
                steering = next;
            }
            else steering = 0;
            float turn = steer ? SteeringAngle(input, pedal, cameraYaw, ratedSpeed, delta, instant) : 0;
            if (!steer) turnAngle = overshoot = 0;
            UpdateTurn(turn, side != 0, delta, type);
            if (turn == 0 || stopped)
            {
                turnSeconds = 0;
                turnLimit = 1;
            }
            // Boards and gliders retain their reflected course until the next start.
            float course = Heading + (wheeled ? 0 : reflectionOffset) + (reversing ? 180 : 0);
            var direction = Forward(course);
            if (!stopped)
            {
                if (!steer || rollingBack || instant && !wheeled && (braking || pedal == 0))
                    direction = Momentum.normalized;
                else if (!instant || wheeled)
                {
                    float response = GripResponse(profile, turn, braking ? 0 : pedal, ratedSpeed, delta);
                    direction = Forward(Mathf.LerpAngle(Yaw(Momentum), course, response));
                    Momentum = direction * Momentum.magnitude;
                }
                float loss = profile.Get(MotionField.TurnLossPercent, 0) * .01f;
                if (turn != 0 && loss > 0)
                {
                    float factor = TurnSpeedFactor(loss, delta);
                    Momentum *= factor;
                    // A held accelerator must not immediately replace the lost speed.
                    turnLimit *= factor;
                }
                if (braking || pedal == 0 && !rollingBack)
                {
                    float deceleration = profile.Get(MotionField.Brake, MotionProfile.DefaultBrake) * .01f;
                    float remaining = Momentum.magnitude - deceleration * delta * (braking ? Mathf.Abs(pedal) : .5f);
                    Momentum = remaining < .00001f ? Vector3.zero : Momentum.normalized * remaining;
                }
            }
            // A climb remains a climb during rollback even though the actual
            // velocity points downhill, until the driver turns away.
            if (rollingBack && steer) direction = Forward(course);
            float throttle = braking || !steer && stopped ? 0 : Mathf.Abs(pedal);
            if (stopped && !rollingBack && throttle == 0) direction = Vector3.zero;
            return Advance(direction, throttle, speed, grounded, delta, GroundNormal, jumping, egg,
                profile.Get(MotionField.UphillPenalty, uphillPenalty * 100) * .01f,
                rollbackAcceleration, profile, rough, braking, ratedSpeed: ratedSpeed, instant: instant && !wheeled);
        }

        public Vector3 Step(float side, float forward, float yaw, float speed, bool grounded, float delta,
            Vector3 normal = default, bool jumping = false, bool egg = false,
            float uphillPenalty = NativePlayerMotor.DefaultUphillPenalty * .01f,
            float rollbackAcceleration = NativePlayerMotor.DefaultRollbackAcceleration * .01f)
        {
            Vector3 direction = Quaternion.Euler(0, yaw, 0) * new Vector3(side, 0, forward).normalized;
            return Advance(direction, forward, speed, grounded, delta, normal, jumping, egg, uphillPenalty,
                rollbackAcceleration, null, false, false, side);
        }

        Vector3 Advance(Vector3 direction, float forward, float speed, bool grounded, float delta, Vector3 normal,
            bool jumping, bool egg, float uphillPenalty, float rollbackAcceleration, MotionProfile profile,
            bool rough, bool braking, float side = 0, float ratedSpeed = 0, bool instant = false)
        {
            if (speed <= 0) { Reset(heading: Heading); return Momentum; }
            var downhill = new Vector3(normal.x, 0, normal.z).normalized;
            // Releasing W during rollback must not turn gravity into ordinary coasting.
            var heading = direction != Vector3.zero ? direction : rollingBack ? -downhill : Momentum.normalized;
            float accelerationTime = profile == null ? delta : AccelerationTime(delta, profile);
            float grade = grounded && !jumping ? Grade(normal, heading) : 0;
            float roughness = rough ? profile.Get(MotionField.Roughness, 0) / 100f : 0;
            float Setting(MotionField field, float fallback) => profile?.Get(field, fallback) ?? fallback;
            float defaultBonus = (ratedSpeed > 0 ? ratedSpeed : speed) * 100 * MotionProfile.DefaultDownhillFraction;
            float bonus = Setting(MotionField.DownhillBonusClasses, defaultBonus)
                * .01f * (1 - roughness) / speed;
            // Subtract before scaling so a 100% penalty leaves exactly zero momentum on Mono.
            float jump = jumping ? (100 - Setting(MotionField.JumpPenalty, MotionProfile.DefaultJumpPenalty)) / 100f : 1;
            float run = egg ? 1 + Setting(MotionField.RunBonus, MotionProfile.DefaultRunBonus) * .01f : 1;
            float scale = (1 + bonus * Mathf.Max(grade, 0)) * jump * run;
            // Change the current momentum once when the modifier changes, including
            // while coasting. Multiplying it every frame would stack the jump penalty.
            // Gravity already accelerates a free roll toward the downhill cap.
            // Its first step has no travel heading yet, so applying the change
            // on the next step would add a frame-dependent burst of speed.
            if (!rollingBack) Momentum *= scale / lastMultiplier;
            lastMultiplier = scale > 0 ? scale : 1;
            speed *= scale;
            // Subtract from the board's rated speed before the directional caps.
            // A steep grade must never make a negative cap or invert the jump multiplier.
            float penalty = Mathf.Max(0, -grade) * uphillPenalty * (1 + roughness);
            float resistance = profile?.Get(MotionField.Resistance) ?? -1;
            float downhillBonus = bonus * 100 * Grade(normal, downhill);
            bool roll = !braking && grounded && !jumping && forward == 0 && resistance >= 0 &&
                (rollingBack || Momentum.sqrMagnitude < .000001f) && downhillBonus > 0 &&
                (downhillBonus >= resistance || Mathf.Approximately(downhillBonus, resistance));
            // A climb can cancel the entire speed limit exactly. Reverse the
            // incoming course on a stall, including on an oblique approach.
            bool stalled = penalty > 0 && (penalty >= speed || Mathf.Approximately(penalty, speed));
            if (rollingBack && braking)
            {
                rollingBack = Momentum.sqrMagnitude > 0;
                return Momentum;
            }
            rollingBack = !braking && (stalled || roll);
            if (rollingBack)
            {
                var reverse = stalled ? -heading : downhill;
                directionalSpeedCap = speed * (1 + bonus * Grade(normal, reverse)) / (1 + bonus * Mathf.Max(grade, 0));
                float along = Vector3.Dot(Momentum, reverse);
                Momentum = along < 0 ? Vector3.zero :
                    reverse * Mathf.Min(directionalSpeedCap, along + rollbackAcceleration * delta);
                return Momentum;
            }
            speed = Mathf.Max(0, speed - penalty);
            if (profile != null)
            {
                directionalSpeedCap = speed;
                Momentum = Vector3.ClampMagnitude(Momentum, speed);
                if (braking || speed == 0 || forward == 0) return Momentum;
                // Bonuses scale the configured curve. They must never activate
                // a saved band above the vehicle's unmodified class limit.
                float maximum = Mathf.Min(speed, ratedSpeed);
                float unitsPerClass = speed / maximum * .01f;
                float current = Momentum.magnitude / unitsPerClass;
                if (instant && Momentum.sqrMagnitude > 0 && Vector3.Dot(direction, Momentum.normalized) < .99999f)
                {
                    // Only the new thrust points along the snapped heading.
                    // Even at the speed cap a perpendicular push can change course.
                    int band = Mathf.FloorToInt(Mathf.Min(current, maximum * 100 - .001f) / 500);
                    float thrust = profile.BandRate(band, maximum * 100) * unitsPerClass * accelerationTime * forward;
                    Momentum = Vector3.ClampMagnitude(Momentum + direction * thrust, speed * turnLimit);
                    return Momentum;
                }
                float next = profile.Accelerate(current, maximum * 100, accelerationTime * forward);
                Momentum = direction * Mathf.Min(next * unitsPerClass, speed * turnLimit);
                return Momentum;
            }
            if (Mathf.Abs(side) < .0001f && Mathf.Abs(forward) < .0001f)
            {
                // Preserve the original 60 Hz coast even on high-refresh displays.
                if (profile == null && penalty > 0) Momentum = Vector3.ClampMagnitude(Momentum, speed * 1.35f);
                Momentum = Momentum.magnitude > .1f ? Momentum * Mathf.Pow(grounded ? .98f : .997f, 60 * delta) : Vector3.zero;
                return Momentum;
            }
            float acceleration, multiplier;
            if (forward < 0) { acceleration = grounded ? .75f : .375f; multiplier = .54f; }
            else if (Mathf.Abs(side) > .9f && forward > .9f) { acceleration = grounded ? .8f : .45f; multiplier = 1.215f; }
            else if (Mathf.Abs(side) > .9f && forward < .1f)
            {
                acceleration = Momentum.magnitude > 10 ? grounded ? 2.5f : 1.25f : grounded ? .9f : .45f;
                multiplier = .9f;
            }
            else { acceleration = grounded ? .85f : .5f; multiplier = 1.35f; }
            directionalSpeedCap = speed * multiplier;
            var target = direction * directionalSpeedCap;
            Momentum = Vector3.Lerp(Momentum, target, acceleration * delta);
            Momentum = Vector3.Lerp(Momentum, target, Vector3.Dot(direction, Momentum.normalized) >= .8f ? 3 * delta : .0001f);
            Momentum = Vector3.ClampMagnitude(Momentum, directionalSpeedCap);
            return Momentum;
        }
        public Vector3 Bounce()
        {
            // UpdateVehicleAcceleration applies its directional cap after the obstacle
            // response too (IL_02ed–0384), so reversing or strafing cannot bounce at 7.5.
            Momentum = -Momentum.normalized * Mathf.Min(7.5f, directionalSpeedCap);
            if (Momentum.sqrMagnitude > .0001f) Heading = Yaw(Momentum);
            return Momentum;
        }
    }
}
