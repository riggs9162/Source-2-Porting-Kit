namespace PortingKit.Addons.Porting;

/// <summary>Every particle function Garry's Mod's Source 1 engine registers, by the list it belongs to, with the attributes it reads.</summary>
/// <remarks>Read from the element unpack tables of the 64-bit <c>garrysmod/bin/win64/client.dll</c> of December 2026, each table tied to its
/// function name and C++ class through the factory that owns it. A function in the wrong list, or an attribute a function does not
/// read, is ignored by the engine without a word, so <see cref="ParticlePort"/> checks everything it writes against this catalogue.
/// Each entry's comment names the Source 1 class, which for most functions is also the Source 2 class.</remarks>
internal static class Source1Particles
{
    /// <summary>Attributes every function reads: when it fades in and out, and whether it runs before or during the end cap.</summary>
    public static readonly string[] Common = ["operator start fadein", "operator end fadein", "operator start fadeout", "operator end fadeout", "operator fade oscillate", "operator time offset seed", "operator time offset min", "operator time offset max", "operator time scale seed", "operator time scale min", "operator time scale max", "operator time strength random scale max", "operator strength scale seed", "operator strength random scale min", "operator strength random scale max", "operator end cap state"];

    /// <summary>Attributes every renderer also reads: the visibility proxy.</summary>
    public static readonly string[] RendererCommon = ["Visibility Proxy Input Control Point Number", "Visibility Proxy Radius", "Visibility input minimum", "Visibility input maximum", "Visibility input dot minimum", "Visibility input dot maximum", "Visibility input distance minimum", "Visibility input distance maximum", "Visibility Alpha Scale minimum", "Visibility Alpha Scale maximum", "Visibility Radius Scale minimum", "Visibility Radius Scale maximum", "Visibility Camera Depth Bias"];

    /// <summary>Functions by list (renderers, operators, initializers, emitters, forces, constraints), then by name, with their own attributes.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> Functions = new Dictionary<string, IReadOnlyDictionary<string, string[]>>(StringComparer.Ordinal)
    {
        ["renderers"] = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["render_animated_sprites"] = ["Visibility Proxy Input Control Point Number", "Visibility Proxy Radius", "Visibility input minimum", "Visibility input maximum", "Visibility input dot minimum", "Visibility input dot maximum", "Visibility input distance minimum", "Visibility input distance maximum", "Visibility Alpha Scale minimum", "Visibility Alpha Scale maximum", "Visibility Radius Scale minimum", "Visibility Radius Scale maximum", "Visibility Camera Depth Bias", "animation rate", "animation_fit_lifetime", "orientation_type", "orientation control point", "second sequence animation rate", "use animation rate as FPS"], // C_OP_RenderSprites
            ["render_sprite_trail"] = ["Visibility Proxy Input Control Point Number", "Visibility Proxy Radius", "Visibility input minimum", "Visibility input maximum", "Visibility input dot minimum", "Visibility input dot maximum", "Visibility input distance minimum", "Visibility input distance maximum", "Visibility Alpha Scale minimum", "Visibility Alpha Scale maximum", "Visibility Radius Scale minimum", "Visibility Radius Scale maximum", "Visibility Camera Depth Bias", "animation rate", "length fade in time", "max length", "min length", "constrain radius to length", "ignore delta time", "tail color and alpha scale factor"], // C_OP_RenderSpritesTrail
            ["render_rope"] = ["subdivision_count", "texel_size", "texture_scroll_rate", "texture_offset", "scale CP start", "scale CP end", "scale texture by CP distance", "scale scroll by CP distance", "scale offset by CP distance"], // C_OP_RenderRope
            ["render_screen_velocity_rotate"] = ["Visibility Proxy Input Control Point Number", "Visibility Proxy Radius", "Visibility input minimum", "Visibility input maximum", "Visibility input dot minimum", "Visibility input dot maximum", "Visibility input distance minimum", "Visibility input distance maximum", "Visibility Alpha Scale minimum", "Visibility Alpha Scale maximum", "Visibility Radius Scale minimum", "Visibility Radius Scale maximum", "Visibility Camera Depth Bias", "rotate_rate(dps)", "forward_angle"], // C_OP_RenderScreenVelocityRotate
            ["Render models"] = ["Visibility Proxy Input Control Point Number", "Visibility Proxy Radius", "Visibility input minimum", "Visibility input maximum", "Visibility input dot minimum", "Visibility input dot maximum", "Visibility input distance minimum", "Visibility input distance maximum", "Visibility Alpha Scale minimum", "Visibility Alpha Scale maximum", "Visibility Radius Scale minimum", "Visibility Radius Scale maximum", "Visibility Camera Depth Bias", "sequence 0 model", "animation rate", "scale animation rate", "animation rate scale field", "orient model z to normal", "skin number", "activity override"] // C_OP_RenderModels
        },
        ["operators"] = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Movement Basic"] = ["gravity", "drag", "max constraint passes"], // C_OP_BasicMovement
            ["Alpha Fade and Decay"] = ["start_alpha", "end_alpha", "start_fade_in_time", "end_fade_in_time", "start_fade_out_time", "end_fade_out_time"], // C_OP_FadeAndKill
            ["Alpha Fade and Decay for Tracers"] = ["start_alpha", "end_alpha", "start_fade_in_time", "end_fade_in_time", "start_fade_out_time", "end_fade_out_time"], // C_OP_FadeAndKillForTracers
            ["Alpha Fade In Random"] = ["fade in time min", "fade in time max", "fade in time exponent", "proportional 0/1"], // C_OP_FadeIn
            ["Alpha Fade Out Random"] = ["fade out time min", "fade out time max", "fade out time exponent", "proportional 0/1", "ease in and out", "fade bias"], // C_OP_FadeOut
            ["Alpha Fade In Simple"] = ["proportional fade in time"], // C_OP_FadeInSimple
            ["Alpha Fade Out Simple"] = ["proportional fade out time"], // C_OP_FadeOutSimple
            ["Clamp Scalar"] = ["output field", "output minimum", "output maximum"], // C_OP_ClampScalar
            ["Clamp Vector"] = ["output field", "output minimum", "output maximum"], // C_OP_ClampVector
            ["Oscillate Scalar"] = ["oscillation field", "oscillation rate min", "oscillation rate max", "oscillation frequency min", "oscillation frequency max", "proportional 0/1", "start time min", "start time max", "end time min", "end time max", "start/end proportional", "oscillation multiplier", "oscillation start phase"], // C_OP_OscillateScalar
            ["Oscillate Scalar Simple"] = ["oscillation field", "oscillation rate", "oscillation frequency", "oscillation multiplier", "oscillation start phase"], // C_OP_OscillateScalarSimple
            ["Oscillate Vector"] = ["oscillation field", "oscillation rate min", "oscillation rate max", "oscillation frequency min", "oscillation frequency max", "proportional 0/1", "start time min", "start time max", "end time min", "end time max", "start/end proportional", "oscillation multiplier", "oscillation start phase"], // C_OP_OscillateVector
            ["Oscillate Vector Simple"] = ["oscillation field", "oscillation rate", "oscillation frequency", "oscillation multiplier", "oscillation start phase"], // C_OP_OscillateVectorSimple
            ["Remap Difference of Sequential Particle Vector to Scalar"] = ["difference minimum", "difference maximum", "input field", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "only active within specified difference", "also set ouput to previous particle"], // C_OP_DifferencePreviousParticle
            ["Remap Scalar"] = ["input field", "input minimum", "input maximum", "output field", "output minimum", "output maximum"], // C_OP_RemapScalar
            ["Lerp Initial Scalar"] = ["start time", "end time", "output field", "value to lerp to"], // C_OP_LerpScalar
            ["Lerp EndCap Scalar"] = ["lerp time", "output field", "value to lerp to"], // C_OP_LerpEndCapScalar
            ["Lerp EndCap Vector"] = ["lerp time", "output field", "value to lerp to"], // C_OP_LerpEndCapVector
            ["Lerp Initial Vector"] = ["start time", "end time", "output field", "value to lerp to"], // C_OP_LerpVector
            ["Remap Speed to Scalar"] = ["input minimum", "input maximum", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "output is scalar of current value"], // C_OP_RemapSpeed
            ["Remap CP Speed to CP"] = ["input control point", "input minimum", "input maximum", "output control point", "Output field 0-2 X/Y/Z", "output minimum", "output maximum"], // C_OP_RemapSpeedtoCP
            ["Remap Particle BBox Volume to CP"] = ["input volume minimum in cubic units", "input volume maximum in cubic units", "output control point", "output minimum", "output maximum"], // C_OP_RemapBoundingVolumetoCP
            ["Remap Average Scalar Value to CP"] = ["Scalar field", "input volume minimum", "input volume maximum", "output control point", "output minimum", "output maximum"], // C_OP_RemapAverageScalarValuetoCP
            ["Ramp Scalar Linear Random"] = ["ramp field", "ramp rate min", "ramp rate max", "start time min", "start time max", "end time min", "end time max", "start/end proportional"], // C_OP_RampScalarLinear
            ["Ramp Scalar Spline Random"] = ["ramp field", "ramp rate min", "ramp rate max", "start time min", "start time max", "end time min", "end time max", "start/end proportional", "ease out", "bias"], // C_OP_RampScalarSpline
            ["Ramp Scalar Linear Simple"] = ["ramp field", "ramp rate", "start time", "end time"], // C_OP_RampScalarLinearSimple
            ["Ramp Scalar Spline Simple"] = ["ramp field", "ramp rate", "start time", "end time", "ease out"], // C_OP_RampScalarSplineSimple
            ["Noise Scalar"] = ["noise coordinate scale", "output field", "output minimum", "output maximum", "additive"], // C_OP_Noise
            ["Noise Vector"] = ["noise coordinate scale", "output field", "output minimum", "output maximum", "additive"], // C_OP_VectorNoise
            ["Lifespan Decay"] = [], // C_OP_Decay
            ["Lifespan Minimum Velocity Decay"] = ["minimum velocity"], // C_OP_VelocityDecay
            ["Lifespan Minimum Alpha Decay"] = ["minimum alpha"], // C_OP_AlphaDecay
            ["Lifespan Minimum Radius Decay"] = ["minimum radius"], // C_OP_RadiusDecay
            ["Lifespan Maintain Count Decay"] = ["count to maintain", "decay delay", "maintain count scale control point", "maintain count scale control point field"], // C_OP_DecayMaintainCount
            ["Cull Random"] = ["Cull Start Time", "Cull End Time", "Cull Time Exponent", "Cull Percentage"], // C_OP_Cull
            ["Rotation Spin Roll"] = ["spin_rate_degrees", "spin_stop_time", "spin_rate_min"], // C_OP_Spin
            ["Rotation Basic"] = [], // C_OP_SpinUpdate
            ["Rotation Spin Yaw"] = ["yaw_rate_degrees", "yaw_stop_time", "yaw_rate_min"], // C_OP_SpinYaw
            ["Radius Scale"] = ["start_time", "end_time", "radius_start_scale", "radius_end_scale", "ease_in_and_out", "scale_bias"], // C_OP_InterpolateRadius
            ["Color Fade"] = ["color_fade", "fade_start_time", "fade_end_time", "ease_in_and_out", "output field"], // C_OP_ColorInterpolate
            ["Movement Lock to Control Point"] = ["control_point_number", "start_fadeout_min", "start_fadeout_max", "start_fadeout_exponent", "end_fadeout_min", "end_fadeout_max", "end_fadeout_exponent", "distance fade range", "lock rotation"], // C_OP_PositionLock
            ["Color Light from Control Point"] = ["Light 1 Control Point", "Light 1 Control Point Offset", "Light 1 Type 0=Point 1=Spot", "Light 1 Color", "Light 1 Dynamic Light", "Light 1 Direction", "Light 1 50% Distance", "Light 1 0% Distance", "Light 1 Spot Inner Cone", "Light 1 Spot Outer Cone", "Light 2 Control Point", "Light 2 Control Point Offset", "Light 2 Type 0=Point 1=Spot", "Light 2 Color", "Light 2 Dynamic Light", "Light 2 Direction", "Light 2 50% Distance", "Light 2 0% Distance", "Light 2 Spot Inner Cone", "Light 2 Spot Outer Cone", "Light 3 Control Point", "Light 3 Control Point Offset", "Light 3 Type 0=Point 1=Spot", "Light 3 Color", "Light 3 Dynamic Light", "Light 3 Direction", "Light 3 50% Distance", "Light 3 0% Distance", "Light 3 Spot Inner Cone", "Light 3 Spot Outer Cone", "Light 4 Control Point", "Light 4 Control Point Offset", "Light 4 Type 0=Point 1=Spot", "Light 4 Color", "Light 4 Dynamic Light", "Light 4 Direction", "Light 4 50% Distance", "Light 4 0% Distance", "Light 4 Spot Inner Cone", "Light 4 Spot Outer Cone", "Initial Color Bias", "Clamp Minimum Light Value to Initial Color", "Clamp Maximum Light Value to Initial Color", "Compute Normals From Control Points", "Half-Lambert Normals"], // C_OP_ControlpointLight
            ["Set child control points from particle positions"] = ["Group ID to affect", "First control point to set", "# of control points to set", "first particle to copy", "set orientation"], // C_OP_SetChildControlPoints
            ["Set control points from particle positions"] = ["First control point to set", "# of control points to set", "first particle to copy", "set orientation"], // C_OP_SetControlPointsToParticle
            ["Set per child control point from particle positions"] = ["Group ID to affect", "control point to set", "# of children to set", "first particle to copy", "set orientation"], // C_OP_SetPerChildControlPoint
            ["Set Control Point Positions"] = ["First Control Point Number", "First Control Point Parent", "First Control Point Location", "Second Control Point Number", "Second Control Point Parent", "Second Control Point Location", "Third Control Point Number", "Third Control Point Parent", "Third Control Point Location", "Fourth Control Point Number", "Fourth Control Point Parent", "Fourth Control Point Location", "Set positions in world space", "Control Point to offset positions from"], // C_OP_SetControlPointPositions
            ["Movement Dampen Relative to Control Point"] = ["control_point_number", "falloff range", "dampen scale"], // C_OP_DampenToCP
            ["Remap Distance Between Two Control Points to Scalar"] = ["distance minimum", "distance maximum", "output field", "output minimum", "output maximum", "starting control point", "ending control point", "ensure line of sight", "LOS collision group", "Maximum Trace Length", "LOS Failure Scalar", "output is scalar of initial random range", "output is scalar of current value"], // C_OP_DistanceBetweenCPs
            ["Remap Distance Between Two Control Points to CP"] = ["distance minimum", "distance maximum", "output control point", "output control point field", "output minimum", "output maximum", "starting control point", "ending control point", "ensure line of sight", "LOS collision group", "Maximum Trace Length", "LOS Failure Scale"], // C_OP_DistanceBetweenCPsToCP
            ["Remap Percentage Between Two Control Points to Scalar"] = ["percentage minimum", "percentage maximum", "output field", "output minimum", "output maximum", "starting control point", "ending control point", "output is scalar of initial random range", "output is scalar of current value", "only active within input range", "treat distance between points as radius"], // C_OP_PercentageBetweenCPs
            ["Remap Percentage Between Two Control Points to Vector"] = ["percentage minimum", "percentage maximum", "output field", "output minimum", "output maximum", "starting control point", "ending control point", "output is scalar of initial random range", "output is scalar of current value", "only active within input range", "treat distance between points as radius"], // C_OP_PercentageBetweenCPsVector
            ["Remap Distance to Control Point to Scalar"] = ["distance minimum", "distance maximum", "output field", "output minimum", "output maximum", "control point", "ensure line of sight", "LOS collision group", "Maximum Trace Length", "LOS Failure Scalar", "output is scalar of initial random range", "output is scalar of current value", "only active within specified distance"], // C_OP_DistanceToCP
            ["Set Control Point To Player"] = ["Control Point Number", "Control Point Offset", "Use Eye Orientation"], // C_OP_SetControlPointToPlayer
            ["Movement Lock to Bone"] = ["control_point_number", "lifetime fade start", "lifetime fade end", "hitbox set"], // C_OP_LockToBone
            ["Set CP Offset to CP Percentage Between Two Control Points"] = ["percentage minimum", "percentage maximum", "percentage bias", "starting control point", "ending control point", "offset control point", "input control point", "output control point", "offset amount", "treat distance between points as radius", "treat offset as scale of total distance"], // C_OP_CPOffsetToPercentageBetweenCPs
            ["Cull when crossing plane"] = ["Control Point for point on plane", "Cull plane offset", "Plane Normal"], // C_OP_PlaneCull
            ["Cull when crossing sphere"] = ["Control Point", "Cull Distance", "Control Point offset", "Cull inside instead of outside"], // C_OP_DistanceCull
            ["Cull relative to model"] = ["control_point_number", "use only bounding box", "cull outside instead of inside", "hitbox set"], // C_OP_ModelCull
            ["Set Control Point To Particles' Center"] = ["Control Point Number to Set", "Center Offset"], // C_OP_SetControlPointToCenter
            ["Movement Match Particle Velocities"] = ["Direction Matching Strength", "Speed Matching Strength", "Control Point to Broadcast Speed and Direction To"], // C_OP_VelocityMatchingForce
            ["Movement Maintain Offset"] = ["Local Space CP", "Desired Offset", "Scale by Radius"], // C_OP_MovementMaintainOffset
            ["Movement Place On Ground"] = ["offset", "kill on no collision", "include water", "max trace length", "trace offset", "collision group", "reference CP 1", "reference CP 2", "CP movement tolerance", "interpolation rate", "interploation distance tolerance cp"], // C_OP_MovementPlaceOnGround
            ["Inherit Attribute From Parent Particle"] = ["Inherited Field", "Scale", "Random Parent Particle Distribution", "Particle Increment Amount"], // C_OP_InheritFromParentParticles
            ["Rotation Orient to 2D Direction"] = ["Rotation Offset", "Spin Strength", "rotation field"], // C_OP_OrientTo2dDirection
            ["Restart Effect after Duration"] = ["Minimum Restart Time", "Maximum Restart Time", "Control Point to Scale Duration", "Control Point Field X/Y/Z", "Only Restart Children", "Child Group ID"], // C_OP_RestartAfterDuration
            ["Stop Effect after Duration"] = ["Duration at which to Stop", "Control Point to Scale Duration", "Control Point Field X/Y/Z", "Destroy All Particles Immediately"], // C_OP_StopAfterCPDuration
            ["Rotation Orient Relative to CP"] = ["Rotation Offset", "Spin Strength", "Control Point", "rotation field"], // C_OP_Orient2DRelToCP
            ["Set Control Point Rotation"] = ["Rotation Axis", "Rotation Rate", "Control Point", "Local Space Control Point"], // C_OP_SetControlPointRotation
            ["Movement Rotate Particle Around Axis"] = ["Rotation Axis", "Rotation Rate", "Control Point", "Use Local Space"], // C_OP_MovementRotateParticleAroundAxis
            ["Rotate Vector Random"] = ["output field", "Rotation Axis Min", "Rotation Axis Max", "Rotation Rate Min", "Rotation Rate Max", "Normalize Ouput"], // C_OP_RotateVector
            ["Movement Max Velocity"] = ["Maximum Velocity", "Override Max Velocity from this CP", "Override CP field"], // C_OP_MaxVelocity
            ["Movement Lag Compensation"] = ["Desired Velocity CP", "Desired Velocity CP Field Override(for speed only)", "Latency CP", "Latency CP field"], // C_OP_LagCompensation
            ["Movement Maintain Position Along Path"] = ["maximum distance", "bulge", "start control point number", "end control point number", "bulge control 0=random 1=orientation of start pnt 2=orientation of end point", "mid point position", "particles to map from start to end", "restart behavior (0 = bounce, 1 = loop )", "cohesion strength", "use existing particle count", "control point movement tolerance"], // C_OP_MaintainSequentialPath
            ["Movement Lock to Saved Position Along Path"] = ["bulge", "start control point number", "end control point number", "bulge control 0=random 1=orientation of start pnt 2=orientation of end point", "mid point position", "Use sequential CP pairs between start and end point"], // C_OP_LockToSavedSequentialPath
            ["Remap Dot Product to Scalar"] = ["use particle velocity for first input", "first input control point", "second input control point", "input minimum (-1 to 1)", "input maximum (-1 to 1)", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "output is scalar of current value", "only active within specified input range"], // C_OP_RemapDotProductToScalar
            ["Remap Control Point to Scalar"] = ["emitter lifetime start time (seconds)", "emitter lifetime end time (seconds)", "input control point number", "input minimum", "input maximum", "input field 0-2 X/Y/Z", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "output is scalar of current value"], // C_OP_RemapCPtoScalar
            ["Normal Lock to Control Point"] = ["control_point_number"], // C_OP_NormalLock
            ["Set Control Point to Impact Point"] = ["Control Point to Set", "Control Point to Trace From", "Trace Direction Override", "Trace Update Rate", "Max Trace Length", "Offset End Point Amount", "trace collision group"], // C_OP_SetControlPointToImpactPoint
            ["Remap Control Point to Vector"] = ["emitter lifetime start time (seconds)", "emitter lifetime end time (seconds)", "input control point number", "input minimum", "input maximum", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "output is scalar of current value", "offset position", "accelerate position", "local space CP"], // C_OP_RemapCPtoVector
            ["Remap Velocity to Vector"] = ["output field", "normalize", "scale factor"], // C_OP_RemapVelocityToVector
            ["Remap CP Velocity to Vector"] = ["output field", "control point", "normalize", "scale factor"], // C_OP_RemapCPVelocityToVector
            ["Set CP Orientation to CP Direction"] = ["input control point", "output control point"], // C_OP_SetCPOrientationToDirection
            ["Remap Direction to CP to Vector"] = ["control point", "output field", "normalize", "offset axis", "offset rotation", "scale factor"], // C_OP_RemapDirectionToCPToVector
            ["Normalize Vector"] = ["output field", "scale factor"], // C_OP_NormalizeVector
            ["Remap Control Point Direction to Vector"] = ["output field", "control point number", "scale factor"] // C_OP_RemapControlPointDirectionToVector
        },
        ["initializers"] = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Position Along Ring"] = ["control point number", "initial radius", "thickness", "min initial speed", "max initial speed", "yaw", "roll", "pitch", "even distribution", "even distribution count", "XY velocity only", "Override CP (X/Y/Z *= Radius/Thickness/Speed)", "Override CP 2 (X/Y/Z *= Pitch/Yaw/Roll)"], // C_INIT_RingWave
            ["Position Along Epitrochoid"] = ["control point number", "first dimension 0-2 (-1 disables)", "second dimension 0-2 (-1 disables)", "radius 1", "radius 2", "point offset", "particle density", "use particle count instead of creation time", "local space", "offset from existing position", "scale from conrol point (radius 1/radius 2/offset)"], // C_INIT_CreateInEpitrochoid
            ["Position on Model Random"] = ["control_point_number", "force to be inside model", "model hitbox scale", "direction bias", "desired hitbox", "hitbox set"], // C_INIT_CreateOnModel
            ["Set Hitbox to Closest Hitbox"] = ["control_point_number", "model hitbox scale", "desired hitbox", "hitbox set"], // C_INIT_SetHitboxToClosest
            ["Set Hitbox Position on Model"] = ["control_point_number", "force to be inside model", "model hitbox scale", "direction bias", "desired hitbox", "hitbox set", "maintain existing hitbox"], // C_INIT_SetHitboxToModel
            ["Position Within Sphere Random"] = ["distance_min", "distance_max", "distance_bias", "distance_bias_absolute_value", "bias in local system", "control_point_number", "speed_min", "speed_max", "speed_random_exponent", "speed_in_local_coordinate_system_min", "speed_in_local_coordinate_system_max", "create in model", "randomly distribute to highest supplied Control Point", "randomly distribution growth time", "scale cp (distance/speed/local speed)"], // C_INIT_CreateWithinSphere
            ["Position Within Box Random"] = ["min", "max", "control point number", "use local space"], // C_INIT_CreateWithinBox
            ["Position Modify Offset Random"] = ["control_point_number", "offset min", "offset max", "offset in local space 0/1", "offset proportional to radius 0/1"], // C_INIT_PositionOffset
            ["Position Modify Place On Ground"] = ["offset", "kill on no collision", "include water", "set normal", "max trace length", "collision group"], // C_INIT_PositionPlaceOnGround
            ["Velocity Random"] = ["control_point_number", "random_speed_min", "random_speed_max", "speed_in_local_coordinate_system_min", "speed_in_local_coordinate_system_max"], // C_INIT_VelocityRandom
            ["Velocity Noise"] = ["Control Point Number", "Time Noise Coordinate Scale", "Spatial Noise Coordinate Scale", "Time Coordinate Offset", "Spatial Coordinate Offset", "Absolute Value", "Invert Abs Value", "output minimum", "output maximum", "Apply Velocity in Local Space (0/1)"], // C_INIT_InitialVelocityNoise
            ["Lifetime Random"] = ["lifetime_min", "lifetime_max", "lifetime_random_exponent"], // C_INIT_RandomLifeTime
            ["Scalar Random"] = ["min", "max", "exponent", "output field"], // C_INIT_RandomScalar
            ["Vector Random"] = ["min", "max", "output field"], // C_INIT_RandomVector
            ["Vector Component Random"] = ["min", "max", "component 0/1/2 X/Y/Z", "output field"], // C_INIT_RandomVectorComponent
            ["Radius Random"] = ["radius_min", "radius_max", "radius_random_exponent"], // C_INIT_RandomRadius
            ["Alpha Random"] = ["alpha_min", "alpha_max", "alpha_random_exponent"], // C_INIT_RandomAlpha
            ["Rotation Random"] = ["rotation_initial", "rotation_offset_min", "rotation_offset_max", "rotation_random_exponent", "randomly_flip_direction"], // C_INIT_RandomRotation
            ["Rotation Speed Random"] = ["rotation_speed_constant", "rotation_speed_random_min", "rotation_speed_random_max", "rotation_speed_random_exponent", "randomly_flip_direction"], // C_INIT_RandomRotationSpeed
            ["Rotation Yaw Random"] = ["yaw_initial", "yaw_offset_min", "yaw_offset_max", "yaw_random_exponent"], // C_INIT_RandomYaw
            ["Color Random"] = ["color1", "color2", "tint_perc", "tint control point", "tint clamp min", "tint clamp max", "tint update movement threshold", "tint blend mode", "light amplification amount", "output field"], // C_INIT_RandomColor
            ["Color Lit Per Particle"] = ["color1", "color2", "light bias", "tint clamp min", "tint clamp max", "tint blend mode", "light amplification amount"], // C_INIT_ColorLitPerParticle
            ["Trail Length Random"] = ["length_min", "length_max", "length_random_exponent"], // C_INIT_RandomTrailLength
            ["Sequence Random"] = ["sequence_min", "sequence_max", "shuffle", "linear"], // C_INIT_RandomSequence
            ["Sequence From Control Point"] = ["control point", "per particle spatial offset", "offset propotional to radius"], // C_INIT_SequenceFromCP
            ["Position Modify Warp Random"] = ["control point number", "warp min", "warp max", "warp transition time (treats min/max as start/end sizes)", "warp transition start time", "reverse warp (0/1)", "use particle count instead of time"], // C_INIT_PositionWarp
            ["Remap Noise to Scalar"] = ["time noise coordinate scale", "spatial noise coordinate scale", "output field", "time coordinate offset", "spatial coordinate offset", "absolute value", "invert absolute value", "output minimum", "output maximum", "world time noise coordinate scale"], // C_INIT_CreationNoise
            ["Position Along Path Random"] = ["maximum distance", "bulge", "start control point number", "end control point number", "bulge control 0=random 1=orientation of start pnt 2=orientation of end point", "mid point position", "randomly select sequential CP pairs between start and end points"], // C_INIT_CreateAlongPath
            ["Move Particles Between 2 Control Points"] = ["minimum speed", "maximum speed", "end spread", "start offset", "end offset", "bias lifetime by trail length", "end control point"], // C_INIT_MoveBetweenPoints
            ["Remap Initial Scalar"] = ["emitter lifetime start time (seconds)", "emitter lifetime end time (seconds)", "input field", "input minimum", "input maximum", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "only active within specified input range"], // C_INIT_RemapScalar
            ["Remap Particle Count to Scalar"] = ["input minimum", "input maximum", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "only active within specified input range"], // C_INIT_RemapParticleCountToScalar
            ["Velocity Inherit from Control Point"] = ["control point number", "velocity scale"], // C_INIT_InheritVelocity
            ["Velocity Set from Control Point"] = ["control point number", "velocity scale", "comparison control point number", "local space control point number", "direction only"], // C_INIT_VelocityFromCP
            ["Lifetime Pre-Age Noise"] = ["time noise coordinate scale", "spatial noise coordinate scale", "time coordinate offset", "spatial coordinate offset", "absolute value", "invert absolute value", "start age minimum", "start age maximum"], // C_INIT_AgeNoise
            ["Lifetime From Sequence"] = ["Frames Per Second"], // C_INIT_SequenceLifeTime
            ["Position In CP Hierarchy"] = ["maximum distance", "bulge", "start control point number", "end control point number", "bulge control 0=random 1=orientation of start pnt 2=orientation of end point", "mid point position", "growth time", "use highest supplied end point", "distance_bias", "distance_bias_absolute_value"], // C_INIT_CreateInHierarchy
            ["Remap Scalar to Vector"] = ["emitter lifetime start time (seconds)", "emitter lifetime end time (seconds)", "input field", "input minimum", "input maximum", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "use local system", "control_point_number"], // C_INIT_RemapScalarToVector
            ["Offset Vector to Vector"] = ["input field", "output field", "output offset minimum", "output offset maximum"], // C_INIT_OffsetVectorToVector
            ["Position Along Path Sequential"] = ["maximum distance", "bulge", "start control point number", "end control point number", "bulge control 0=random 1=orientation of start pnt 2=orientation of end point", "mid point position", "particles to map from start to end", "restart behavior (0 = bounce, 1 = loop )", "Use sequential CP pairs between start and end point", "Save Offset"], // C_INIT_CreateSequentialPath
            ["Velocity Repulse from World"] = ["minimum velocity", "maximum velocity", "collision group", "control_point_number", "Per Particle World Collision Tests", "Use radius for Per Particle Trace Length", "Offset instead of accelerate", "Offset proportional to radius 0/1", "Trace Length", "Inherit from Parent", "control points to broadcast to children (n + 1)", "Child Group ID to affect"], // C_INIT_InitialRepulsionVelocity
            ["Rotation Yaw Flip Random"] = ["Flip Percentage"], // C_INIT_RandomYawFlip
            ["Sequence Two Random"] = ["sequence_min", "sequence_max"], // C_INIT_RandomSecondSequence
            ["Remap Control Point to Scalar"] = ["emitter lifetime start time (seconds)", "emitter lifetime end time (seconds)", "input control point number", "input minimum", "input maximum", "input field 0-2 X/Y/Z", "output field", "output minimum", "output maximum", "output is scalar of initial random range"], // C_INIT_RemapCPtoScalar
            ["Remap Control Point to Vector"] = ["emitter lifetime start time (seconds)", "emitter lifetime end time (seconds)", "input control point number", "input minimum", "input maximum", "output field", "output minimum", "output maximum", "output is scalar of initial random range", "offset position", "accelerate position", "local space CP"], // C_INIT_RemapCPtoVector
            ["Position From Chaotic Attractor"] = ["Pickover A Parameter", "Pickover B Parameter", "Pickover C Parameter", "Pickover D Parameter", "Speed Min", "Speed Max", "Uniform speed", "Relative Control point number", "Scale"], // C_INIT_ChaoticAttractor
            ["Position From Parent Particles"] = ["Inherited Velocity Scale", "Random Parent Particle Distribution", "Particle Increment Amount"], // C_INIT_CreateFromParentParticles
            ["Inherit Initial Value From Parent Particle"] = ["Inherited Field", "Scale", "Random Parent Particle Distribution", "Particle Increment Amount"], // C_INIT_InheritFromParentParticles
            ["Remap Initial Distance to Control Point to Scalar"] = ["distance minimum", "distance maximum", "output field", "output minimum", "output maximum", "control point", "ensure line of sight", "LOS collision group", "Maximum Trace Length", "LOS Failure Scalar", "output is scalar of initial random range", "only active within specified distance"], // C_INIT_DistanceToCPInit
            ["Lifetime from Time to Impact"] = ["trace collision group", "maximum trace length", "trace offset", "trace recycle tolerance", "maximum points to cache", "bias distance", "collide with water"], // C_INIT_LifespanFromVelocity
            ["Position from Parent Cache"] = ["Local Offset Min", "Local Offset Max", "Set Normal"], // C_INIT_CreateFromPlaneCache
            ["Cull relative to model"] = ["control_point_number", "use only bounding box", "cull outside instead of inside", "hitbox set"], // C_INIT_ModelCull
            ["Cull relative to Ray Trace Environment"] = ["cull on miss", "velocity test adjust lifespan", "use velocity for test direction", "test direction", "cull normal", "ray trace environment name"], // C_INIT_RtEnvCull
            ["Normal Align to CP"] = ["control_point_number"], // C_INIT_NormalAlignToCP
            ["Normal Modify Offset Random"] = ["control_point_number", "offset min", "offset max", "offset in local space 0/1", "normalize output 0/1"], // C_INIT_NormalOffset
            ["Remap Speed to Scalar"] = ["emitter lifetime start time (seconds)", "emitter lifetime end time (seconds)", "control point number (ignored if per particle)", "per particle", "input minimum", "input maximum", "output field", "output minimum", "output maximum", "output is scalar of initial random range"], // C_INIT_RemapSpeedToScalar
            ["Remap Initial Direction to CP to Vector"] = ["control point", "output field", "normalize", "offset axis", "offset rotation", "scale factor"], // C_INIT_RemapInitialDirectionToCPToVector
            ["Remap CP Orientation to Rotation"] = ["control point", "rotation field", "axis", "offset rotation"] // C_INIT_RemapInitialCPDirectionToRotation
        },
        ["emitters"] = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["emit_instantaneously"] = ["emission_start_time", "emission_start_time max", "num_to_emit_minimum", "num_to_emit", "maximum emission per frame", "emission count scale control point", "emission count scale control point field"], // C_OP_InstantaneousEmitter
            ["emit_continuously"] = ["emission_start_time", "emission_rate", "emission_duration", "scale emission to used control points", "use parent particles for emission scaling", "emission count scale control point", "emission count scale control point field"], // C_OP_ContinuousEmitter
            ["emit noise"] = ["emission_start_time", "emission_duration", "scale emission to used control points", "time noise coordinate scale", "time coordinate offset", "absolute value", "invert absolute value", "emission minimum", "emission maximum", "world time noise coordinate scale"], // C_OP_NoiseEmitter
            ["emit to maintain count"] = ["emission start time", "count to maintain", "maintain count scale control point", "maintain count scale control point field"] // C_OP_MaintainEmitter
        },
        ["forces"] = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["random force"] = ["min force", "max force"], // C_OP_RandomForce
            ["Create vortices from parent particles"] = ["amount of force", "twist axis", "flip twist axis with yaw"], // C_OP_ParentVortices
            ["twist around axis"] = ["amount of force", "twist axis", "object local space axis 0/1"], // C_OP_TwistAroundAxis
            ["Pull towards control point"] = ["amount of force", "falloff power", "control point number"], // C_OP_AttractToControlPoint
            ["Force based on distance from plane"] = ["Min distance from plane", "Force at Min distance", "Max Distance from plane", "Force at Max distance", "Plane Normal", "Control point number", "Exponent"], // C_OP_ForceBasedOnDistanceToPlane
            ["time varying force"] = ["time to start transition", "starting force", "time to end transition", "ending force"], // C_OP_TimeVaryingForce
            ["turbulent force"] = ["Noise scale 0", "Noise amount 0", "Noise scale 1", "Noise amount 1", "Noise scale 2", "Noise amount 2", "Noise scale 3", "Noise amount 3"] // C_OP_TurbulenceForce
        },
        ["constraints"] = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Constrain distance to control point"] = ["minimum distance", "maximum distance", "control point number", "offset of center", "global center point"], // C_OP_ConstrainDistance
            ["Constrain distance to path between two control points"] = ["minimum distance", "maximum distance", "maximum distance middle", "maximum distance end", "travel time", "random bulge", "start control point number", "end control point number", "bulge control 0=random 1=orientation of start pnt 2=orientation of end point", "mid point position"], // C_OP_ConstrainDistanceToPath
            ["Prevent passing through a plane"] = ["control point number", "plane point", "plane normal", "global origin", "global normal"], // C_OP_PlanarConstraint
            ["Prevent passing through static part of world"] = [], // C_OP_WorldCollideConstraint
            ["Collision via traces"] = ["collision mode", "amount of bounce", "amount of slide", "radius scale", "brush only", "collision group", "control point offset for fast collisions", "control point movement distance tolerance", "kill particle on collision", "minimum speed to kill on collision", "Confirm Collision", "trace accuracy tolerance"], // C_OP_WorldTraceConstraint
            ["Constrain particles to a box"] = ["min coords", "max coords"] // C_OP_BoxConstraint
        }
    };

    /// <summary>Whether a function of a list reads an attribute.</summary>
    public static bool Reads(string list, string function, string attribute) =>
        Common.Contains(attribute) || list == "renderers" && RendererCommon.Contains(attribute) ||
        Functions.TryGetValue(list, out var functions) && functions.TryGetValue(function, out var attributes) && attributes.Contains(attribute);

    /// <summary>Whether a list has a function of that name.</summary>
    public static bool Has(string list, string function) => Functions.TryGetValue(list, out var functions) && functions.ContainsKey(function);
}
