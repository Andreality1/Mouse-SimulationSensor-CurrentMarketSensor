// 46_0: the LED sits on the lens light pipe face and its light leaves at the pipe exit to light the paper.
// Brightness: the datasheet radiant intensity at the drive current, times the pipe share (UpdateLedDesign, LedScaleK46).
// Lens geometry as in 45_0 (UpdateLensA45).
using UnityEngine;
using UnityEngine.Rendering;

// 40_0: roadmap steps 6-10 on the 39_0 split (drawing only; the sensor kernels and every physics result are unchanged):
// environment importance sampling with MIS, studio lights by power, LED disk light (step 6); ray-cone texture filtering
// (step 7); physical camera exposure and depth of field, optional Bayer camera sensor (step 8); denoiser guides through
// clear parts and per-pixel noise (step 9); photo comparison and a white furnace test (step 10).
// 41_0: measured inputs - reflectance spectra for the paper, ink and case compound, the camera's own spectral
// sensitivities with a fitted color matrix, thin passivation films on the silicon die - and a per-region color comparison
// with the reference photo (CIEDE2000).
// 42_0: datasheet sizes. The sensor package (molded body, aperture boss, 8 staggered leads) is drawn at the size of the
// PixArt PMW3320DB-TYDU outline drawing (Figure 3, document LED_SPC_8C_PKG_005; the Avago ADNS-2620 Figure 2 gives the same
// body), placed as the Avago HDNS-2100 lens datasheet says (sensor lid 7.45 mm above the paper). The lens takes the
// HDNS-2100 values: object to image 8.823 mm at 1:1, numerical aperture 0.13, polycarbonate n = 1.5818. The package is
// drawing only (main view and focus); the lens values feed the sensor image too.
// 43_0: the HDNS-2100 lens part itself, from its outline drawing (flange, lens housing the sensor rests on, boss hole,
// LED light pipe, light exit), as one clear polycarbonate piece around the imaging lens. Drawing only (main view and
// focus).
// 44_0: same as 43_0; the main view shader is compiled without the optimizer (fast compile, slower picture).
// Compute files: Compu_SimulationSensor_46_0_*.compute, shared code Compu_SimulationSensor_46_0_Common.hlsl.
[RequireComponent(typeof(Camera))]
public class Main_SimulationSensor_46_0 : MonoBehaviour
{
    public enum MouseMotion { Static, Linear, Circular }

    [Header("Dependencies")]
    // 39_0: one compute file per kernel group (38_0 used one file for all kernels). In the editor, empty slots are filled
    // from Assets/Compu_SimulationSensor_46_0_*.compute (see OnValidate).
    [Tooltip("Compu_SimulationSensor_46_0_Trace.compute: the path tracer of the main view (CSMain).")]
    [SerializeField] private ComputeShader traceShader;
    [Tooltip("Compu_SimulationSensor_46_0_Sensor.compute: the sensor image (CSSensor4, CSSensor8, CSSensor16).")]
    [SerializeField] private ComputeShader sensorShader;
    [Tooltip("Compu_SimulationSensor_46_0_Post.compute: tone map and bloom (CSFinal, CSBloomPre, CSBloomBlur).")]
    [SerializeField] private ComputeShader postShader;
    [Tooltip("Compu_SimulationSensor_46_0_Focus.compute: autofocus (CSFocus).")]
    [SerializeField] private ComputeShader focusShader;
    [Tooltip("Compu_SimulationSensor_46_0_Denoise.compute: denoiser (CSDenoise).")]
    [SerializeField] private ComputeShader denoiseShader;

    // 46_0: the LED sits on the lens light pipe face (the HDNS-2200 clip holds the LED there, per the datasheet). Its light
    // leaves at the pipe exit and lights the paper: a point at the exit's inner face, aimed at the paper spot, beam cos^m.
    [Header("LED (Lite-On LTE-C216-P-W on the lens light pipe, 46_0)")]
    [Tooltip("Radiant intensity at the test current below (datasheet typical, DS50-2013-0034 rev B, 2014): 3.0 mW/sr at 20 mA; minimum 2.2 mW/sr. The 2022 revision could not be read (404).")]
    [SerializeField, Min(0.0f)] private float ledRadiantIntensityMWsr = 3.0f;
    [Tooltip("Test current of the radiant intensity above (datasheet: 20 mA).")]
    [SerializeField, Min(0.1f)] private float ledTestCurrentMA = 20.0f;
    [Tooltip("Drive current. 60 mA = the listed maximum forward current. The output is taken as proportional to the current (assumption).")]
    [SerializeField, Range(1.0f, 60.0f)] private float ledDriveCurrentMA = 60.0f;
    [Tooltip("Share of the LED light that the light pipe delivers to the exit. No source gives it: 1 = all the light (upper bound).")]
    [SerializeField, Range(0.0f, 1.0f)] private float ledPipeTransmission = 1.0f;
    [Tooltip("Viewing angle 2 x theta-half (datasheet page 4): 100 degrees. The light is at half strength 50 degrees away from the aim.")]
    [SerializeField, Range(10.0f, 170.0f)] private float ledBeamAngleDeg = 100.0f;
    [SerializeField, HideInInspector] private int ledSizeVersion = 0;   // one-time LED size update, see ApplyLedSizeUpdate()
    [Tooltip("Body length x width x height (datasheet page 2). The length lies sideways (along X). The height runs along the aim, with the window on the front face.")]
    [SerializeField] private Vector3 ledBodySizeMM = new Vector3(1.60f, 0.80f, 0.60f);
    [Tooltip("LED base (its own small board), at the back of the body (datasheet page 2). The clear top is the rest of the height.")]
    [SerializeField, Min(0.0f)] private float ledBaseMM = 0.25f;
    [Tooltip("Radius of the round window in the clear top (datasheet page 2: R0.50).")]
    [SerializeField, Min(0.01f)] private float ledWindowRadiusMM = 0.30f;
    [Tooltip("Glow of the LED window in the main view only. Does not change the sensor image.")]
    [SerializeField] private float lightIntensity = 150000.0f;

    [Header("Light Shield (mm)")]
    [Tooltip("The housing walls reach down to this height above the paper. It must be above the useful light and below the direct LED-to-lens light (see LED Results). Chosen value.")]
    [SerializeField, Min(0.0f)] private float shieldBottomHeightMM = 0.6f;

    [Header("Mouse Size Limit (mm)")]
    [Tooltip("Whole mouse, width (X) x depth (Z), centered on the sensor axis. Set by the project.")]
    [SerializeField] private Vector2 mouseSizeLimitMM = new Vector2(17.5f, 17.5f);
    [Tooltip("Whole mouse height above the paper. Set by the project.")]
    [SerializeField, Min(0.1f)] private float mouseHeightLimitMM = 3.0f;

    [Header("1:1 Optics - the input (mm)")]
    [Tooltip("a: from the surface (mean height of the rough patch) to the lens center. At 1:1 the lens center to the sensor is also a. The lens is calculated from this one value.")]
    [SerializeField, Min(0.1f)] private float surfaceToLensMM = 0.9f;

    [Header("Height Limit (mm)")]
    [Tooltip("Maximum height from the surface to the top of the chip.")]
    [SerializeField, Min(0.1f)] private float heightLimitMM = 2.5f;
    [Tooltip("PAW3220LU-TJDU package height (product brief, Table 2).")]
    [SerializeField, Min(0.0f)] private float chipHeightMM = 0.665f;
    [Tooltip("PAW3220LU-TJDU glass surface to wafer (product brief, Table 2). The wafer is the sensor plane.")]
    [SerializeField, Min(0.0f)] private float chipGlassToWaferMM = 0.405f;
    // 23_0 (stage 6.2): the chip glass bends the light. Glass thickness = Chip Glass To Wafer (0.405, Figure 3 C3).
    [Tooltip("23_0: index of the chip glass at 850 nm. REPRESENTATIVE: the PAW3220 glass type is not published. 1.51 = N-BK7 at 852 nm (Schott); D 263 cover glass is 1.523 at 589 nm (Schott datasheet), a little lower at 850 nm. Focus shift changes only 0.135-0.139 mm over 1.50-1.523.")]
    [SerializeField, Range(1.3f, 2.0f)] private float chipGlassIndex = 1.51f;
    [Tooltip("23_0: ON = the chip sits higher by the focus shift so the image stays sharp at 1:1 (lens, pinhole and lens-to-paper unchanged). OFF = the chip stays where it was: shows the blur the glass adds.")]
    [SerializeField] private bool refocusForGlass = true;
    [Tooltip("23_0: sensor array center minus chip center, X and Z (PAW3220 Figure 3: -3.09115, 328.20455 um). The chip body and its housing sit off the lens axis by this much; the lens stays centered on the sensor. If the chip is mounted mirrored, flip the sign.")]
    [SerializeField] private Vector2 sensorOffsetMM = new Vector2(-0.0031f, 0.3282f);

    [Header("Lens Part From Datasheet (43_0, Avago HDNS-2100, drawing only)")]
    [Tooltip("ON (needs Real Geometry and Show Lens Holder on): the whole HDNS-2100 molded lens part is drawn around the imaging lens, as one clear polycarbonate piece (index = Refractive Index): flange, lens housing, hole for the sensor boss, LED light pipe and light exit. It replaces the small lens holder plate. Drawing only: the sensor image is unchanged. Heights are measured from the lens reference plane (Lens Reference Plane, datasheet A = 2.4 mm above the paper).")]
    [SerializeField] private bool showLensPart = true;
    [Tooltip("Flange diameter 42.00 (outline drawing).")]
    [SerializeField, Min(1.0f)] private float lensPartFlangeDiameterMM = 42.00f;
    [Tooltip("Distance between the two flats of the flange 39.50 (outline drawing). The flats run along the light pipe direction.")]
    [SerializeField, Min(1.0f)] private float lensPartFlangeFlatsMM = 39.50f;
    [Tooltip("Flange thickness 1.30 (outline drawing, side view).")]
    [SerializeField, Min(0.05f)] private float lensPartFlangeThicknessMM = 1.30f;
    [Tooltip("Flange center measured from the lens axis, toward the light pipe. ESTIMATE: 2.1 measured on the drawing (not dimensioned).")]
    [SerializeField] private float lensPartFlangeOffsetMM = 2.1f;
    [Tooltip("Lens housing top above the reference plane 5.05 (outline drawing). With A = 2.4 this is the 7.45 where the sensor lid rests (datasheet B).")]
    [SerializeField, Min(0.1f)] private float lensPartHousingHeightMM = 5.05f;
    [Tooltip("Width of the housing top 8.00 (outline drawing, end view), across the pin rows.")]
    [SerializeField, Min(0.1f)] private float lensPartTopWidthMM = 8.00f;
    [Tooltip("Length of the housing top along the light pipe direction. ESTIMATE: about 15 measured on the drawing (not dimensioned).")]
    [SerializeField, Min(0.1f)] private float lensPartTopLengthMM = 15.0f;
    [Tooltip("Housing side slope, run per unit of height. ESTIMATE: 1 = 45 degrees, as drawn.")]
    [SerializeField, Range(0.0f, 3.0f)] private float lensPartSideSlope = 1.0f;
    [Tooltip("Housing wall thickness. ESTIMATE (not dimensioned).")]
    [SerializeField, Min(0.05f)] private float lensPartWallMM = 0.8f;
    [Tooltip("Hole in the housing top for the sensor's aperture boss. ESTIMATE: boss 4.12 + clearance.")]
    [SerializeField, Min(0.1f)] private float lensPartBossHoleMM = 4.30f;
    [Tooltip("LED light pipe top above the reference plane 10.45 (outline drawing).")]
    [SerializeField, Min(0.1f)] private float lensPartPipeTopMM = 10.45f;
    [Tooltip("Lens axis to the far end of the light pipe top 14.53 (outline drawing).")]
    [SerializeField, Min(0.1f)] private float lensPartPipeReachMM = 14.53f;
    [Tooltip("Light pipe width 6.00 (outline drawing, end view).")]
    [SerializeField, Min(0.1f)] private float lensPartPipeWidthMM = 6.00f;
    [Tooltip("Light exit: below the reference plane 1.15 (outline drawing).")]
    [SerializeField, Min(0.0f)] private float lensPartExitBelowMM = 1.15f;
    [Tooltip("Light exit: lens axis to its outer edge 9.85 (outline drawing).")]
    [SerializeField, Min(0.1f)] private float lensPartExitOuterMM = 9.85f;
    [Tooltip("Light exit length along the light pipe direction. ESTIMATE: 2.0 measured on the drawing.")]
    [SerializeField, Min(0.05f)] private float lensPartExitLengthMM = 2.0f;
    [Tooltip("Direction of the light pipe from the lens axis: +Z or -Z (along the pin rows, the side where the sensor body is shorter by default).")]
    [SerializeField] private bool lensPartPipeTowardPlusZ = true;

    [Header("Sensor Package From Datasheet (42_0, drawing only)")]
    [Tooltip("ON (needs Real Geometry on): the sensor case is drawn as the real 8-pin staggered DIP package at its datasheet size instead of the small open-top housing. Drawing only: the sensor image keeps the old housing for its stray light.")]
    [SerializeField] private bool datasheetPackage = true;
    [Tooltip("Molded body: X = across the pin rows 9.10, Y = height 3.10, Z = along the pin rows 9.90 (PMW3320DB-TYDU Figure 3; ADNS-2620: 9.10 x 3.18 x 9.90).")]
    [SerializeField] private Vector3 packageBodyMM = new Vector3(9.10f, 3.10f, 9.90f);
    [Tooltip("HDNS-2100 B: sensor lid (the body's bottom face, resting on the lens) to the paper, typical 7.45 mm. ADNS-2620 Figure 4: board top 7.45 mm.")]
    [SerializeField, Min(0.0f)] private float packageLidHeightMM = 7.45f;
    [Tooltip("Round aperture boss under the body: diameter 4.12 (PMW3320DB; ADNS-2620 5.00 / 5.60).")]
    [SerializeField, Min(0.1f)] private float packageBossDiameterMM = 4.12f;
    [Tooltip("Boss height below the body: 4.50 - 3.10 = 1.40 (PMW3320DB; ADNS-2620 1.42).")]
    [SerializeField, Min(0.0f)] private float packageBossHeightMM = 1.40f;
    [Tooltip("Clear optical path (the hole in the boss): diameter 0.70 (PMW3320DB).")]
    [SerializeField, Min(0.01f)] private float packageClearPathMM = 0.70f;
    [Tooltip("Aperture center measured from the body's -X edge and -Z edge: 4.55 (centered across the rows) and 3.92 (along the rows) - PMW3320DB bottom view. ADNS-2620: 4.55 and 4.45.")]
    [SerializeField] private Vector2 packageApertureFromEdgeMM = new Vector2(4.55f, 3.92f);
    [Tooltip("Lead pitch along a row 2.00 (both datasheets).")]
    [SerializeField, Min(0.1f)] private float packagePinPitchMM = 2.00f;
    [Tooltip("Offset between the two lead rows ('lead offset') 1.00 (both datasheets).")]
    [SerializeField] private float packagePinStaggerMM = 1.00f;
    [Tooltip("Lead width at the tip 0.50 (both datasheets).")]
    [SerializeField, Min(0.01f)] private float packagePinWidthMM = 0.50f;
    [Tooltip("Lead width at the shoulder, where it leaves the body: 0.90 (ADNS-2620).")]
    [SerializeField, Min(0.01f)] private float packagePinShoulderWidthMM = 0.90f;
    [Tooltip("Lead metal thickness 0.25 (ADNS-2620).")]
    [SerializeField, Min(0.01f)] private float packagePinThicknessMM = 0.25f;
    [Tooltip("Span over the leads at the shoulder (outside) 12.85 (both datasheets).")]
    [SerializeField, Min(0.1f)] private float packagePinSpanMM = 12.85f;
    [Tooltip("Body top down to the lead shoulder 1.00 (ADNS-2620).")]
    [SerializeField, Min(0.0f)] private float packagePinShoulderBelowTopMM = 1.00f;
    [Tooltip("Lead length below the shoulder 5.15 (both datasheets); the leads bend 90 degrees down toward the board.")]
    [SerializeField, Min(0.0f)] private float packagePinLengthMM = 5.15f;
    [Tooltip("Rounding of the body edges. ESTIMATE (not in the drawings).")]
    [SerializeField, Range(0.0f, 0.5f)] private float packageEdgeRoundMM = 0.15f;
    [Tooltip("42_0 result: where the die and the lens sit in the package.")]
    [SerializeField] private string packageStatus = "";

    [Header("Sensor Housing (mm, open top)")]
    [Tooltip("PAW3220LU-TJDU body size along X (product brief, Table 2).")]
    [SerializeField, Min(0.1f)] private float chipBodyWidthMM = 1.5366f;
    [Tooltip("PAW3220LU-TJDU body size along Z (product brief, Table 2).")]
    [SerializeField, Min(0.1f)] private float chipBodyDepthMM = 1.8756f;
    [Tooltip("Space between the chip and each side wall. 0 = walls touch the chip.")]
    [SerializeField, Min(0.0f)] private float chipToWallGapMM = 0.0f;
    [Tooltip("Thickness of the four side walls.")]
    [SerializeField, Min(0.01f)] private float housingWallMM = 0.2f;
    [Tooltip("Thickness of the floor = the plate the pinhole is cut through.")]
    [SerializeField, Min(0.005f)] private float housingFloorMM = 0.05f;

    [Header("Mouse Motion (mm, on the surface)")]
    [SerializeField] private MouseMotion motion = MouseMotion.Static;
    [SerializeField] private Vector2 mouseStartXZ = new Vector2(0.0f, 0.0f);
    [SerializeField] private Vector2 motionAmplitude = new Vector2(1.0f, 0.0f);
    [SerializeField] private float motionFrequencyHz = 0.25f;

    [Header("Lens From Datasheet (42_0, Avago HDNS-2100)")]
    [Tooltip("ON: the lens is set from the HDNS-2100 lens datasheet every frame: Surface To Lens (a), Lens Diameter and Refractive Index below are overwritten (they keep the last values when you switch it off). The lens shape stays this script's spherical biconvex 1:1 lens; the datasheet gives its distances and aperture, not its surfaces. The sensor image changes with it.")]
    [SerializeField] private bool lensFromDatasheet = true;
    [Tooltip("HDNS-2100: object to image distance, typical 8.823 mm (8.735-8.911), magnification 1.00. Here: paper to sensor plane (die), so a = (this - glass focus shift) / 2.")]
    [SerializeField, Min(1.0f)] private float lensObjectToImageMM = 8.823f;
    [Tooltip("HDNS-2100: numerical aperture, typical 0.13 (0.10-0.16). Sets the lens diameter: D = 2 x a x tan(asin(NA)).")]
    [SerializeField, Range(0.02f, 0.5f)] private float lensNumericalAperture = 0.13f;
    [Tooltip("HDNS-2100: lens material polycarbonate, n = 1.5818 at 639 nm (1.5800-1.5840). At the 850 nm LED polycarbonate is about 1.572.")]
    [SerializeField, Range(1.2f, 2.0f)] private float lensIndexDatasheet = 1.5818f;
    [Tooltip("HDNS-2100 A: object surface to the lens reference plane, typical 2.4 mm (2.3-2.5). Shown for reference: this script's lens is a single biconvex lens, its center sits at a.")]
    [SerializeField] private float lensReferencePlaneMM = 2.4f;

    [Header("Lens Design")]
    // 18_0: largest diameter that keeps the image center sharp (blur under 1 pixel = 0.03 mm, also with the paper ±0.1 mm),
    // from a ray trace of this lens design at a = 0.9. 1.8x the light of 0.15. Made by two-photon 3D printing (fits easily: up to 3.5-4 mm).
    [Tooltip("18_0: 0.20 = largest size that keeps the image center sharp (ray trace, a = 0.9, spherical biconvex). Halfway out the blur is 0.035 (just over 1 pixel). Was 0.15 (estimate).")]
    [SerializeField, Min(0.01f)] private float lensDiameterMM = 0.20f;
    [Tooltip("ON: Full optical lens refraction. OFF: Renders lens as a simple 3D shaded object with basic lighting/shadow response.")]
    [SerializeField] private bool enableLensVisuals = true;

    [Header("Lens Material & Shape (biconvex)")]
    [SerializeField, Range(1.2f, 2.0f)] private float refractiveIndex = 1.5f;
    [SerializeField, Min(0.005f)] private float lensEdgeThicknessMM = 0.05f;
    [SerializeField] private bool useRealLens = true;

    [Header("Lens Results (calculated - edits are ignored)")]
    [SerializeField] private string lensStatus;
    [SerializeField] private float focalLengthMM;
    [SerializeField] private float curvatureRadiusMM;
    [SerializeField] private float centerThicknessMM;
    [SerializeField] private float principalPlaneOffsetMM;
    [SerializeField] private float lensCenterToSensorMM;  // = a at 1:1
    [SerializeField] private float gapMM;                 // lowest point of the lens to the surface
    [SerializeField] private float sensorToSurfaceMM;     // = 2a
    [SerializeField] private float surfaceToChipTopMM;    // 2a + (chip height - glass to wafer)

    [Header("Chip Glass Results (23_0, calculated - edits are ignored)")]
    [SerializeField] private float glassFeltThicknessMM;   // glass thickness / index: the air distance the light "feels"
    [SerializeField] private float focusShiftMM;           // glass thickness - felt thickness
    [SerializeField] private float dieHeightMM;            // sensor plane (die) above the surface
    [SerializeField] private float glassBottomHeightMM;    // chip face (glass bottom) above the surface
    [SerializeField] private float glassTransmissionPct;   // straight-in light through the glass face (Fresnel)
    [SerializeField] private float pixelSizeMM;            // sensor size / 30
    [SerializeField] private bool underHeightLimit;
    [SerializeField] private float magnificationResult;   // 1.0 at 1:1
    [SerializeField] private float fNumber;
    [SerializeField] private Vector2 fieldOfViewMM;

    [Header("Housing Results (calculated - edits are ignored)")]
    [SerializeField] private float pinholeDiameterMM;       // = lens diameter
    [SerializeField] private float floorAboveLensCenterMM;  // floor underside = lens top = half the lens thickness
    [SerializeField] private float floorUndersideHeightMM;  // above the surface
    [SerializeField] private float floorTopHeightMM;        // above the surface
    [SerializeField] private float housingHeightMM;         // floor underside to chip top
    [SerializeField] private Vector2 housingOutsideSizeMM;  // X, Z
    [SerializeField] private float floorToChipAirMM;        // floor top to the bottom (glass) of the chip

    // 17_0: lens holder plate. One clear piece with the lens (same material), it fills the inside of the walls
    // under the floor and is joined to the floor underside. Built only from values already typed above.
    [Header("Lens Holder Results (calculated - edits are ignored)")]
    [SerializeField] private Vector2 holderSizeMM;          // X, Z = chip body + 2 x Chip To Wall Gap (inside of the walls)
    [SerializeField] private float holderBottomHeightMM;    // = a - Lens Edge Thickness / 2 (bottom of the lens edge)
    [SerializeField] private float holderTopHeightMM;       // = floor underside (joined to the floor)
    [SerializeField] private float holderThicknessMM;       // top - bottom

    // 19_0 (stage 6.1): the pinhole floor clips the rays going to the outer pixels (vignetting).
    // Straight-line check from the sensor edge to the lens center plane through both floor faces (the image itself is fully traced).
    [Header("Vignetting Results (calculated - edits are ignored)")]
    [SerializeField] private float lightAtHalfwayPct;       // halfway from the center to the sensor edge, % of the center light
    [SerializeField] private float lightAtEdgePct;          // middle of the sensor edge (X), % of the center light
    [SerializeField] private float lightAtCornerPct;        // sensor corner, % of the center light

    [Header("LED Results (calculated - edits are ignored)")]
    [SerializeField] private string ledStatus;
    [SerializeField] private float ledSpotIrradianceWm2;    // 46_0: LED irradiance at the paper spot (W/m2) = 1000 x mW/sr x cos / d^2
    [SerializeField] private float ledVsPlacement45;        // 46_0: the same over the 45_0 placement at 20 mA (1.00 = 45_0)
    [SerializeField] private float ledDistanceFromAxisMM;   // window center, along Z
    [SerializeField] private float ledToSpotMM;             // window center to the paper spot
    [SerializeField] private float ledLowestPointMM;        // above the paper
    [SerializeField] private float ledHighestPointMM;       // above the paper
    [SerializeField] private float ledNearestZMM;           // closest body point to the sensor axis
    [SerializeField] private float ledFarthestZMM;          // farthest body point from the sensor axis
    [SerializeField] private float angleAtNearEdgeDeg;      // light angle at the patch edge nearest the LED
    [SerializeField] private float angleAtFarEdgeDeg;       // light angle at the far patch edge
    [SerializeField] private float beamPower;               // m in cos^m, from the beam angle
    [SerializeField] private float beamAtPatchCornersPct;   // beam strength at the patch corners, % of the aim
    [SerializeField] private float usefulLightAtShieldMM;   // highest LED-to-patch ray where it crosses the shield
    [SerializeField] private float fogLightAtShieldMM;      // lowest LED-to-lens ray where it crosses the shield
    [SerializeField] private bool shieldPassesUsefulLight;
    [SerializeField] private bool shieldBlocksFogLight;
    [SerializeField] private float mouseHighestPointMM;     // LED or chip, whichever is higher
    [SerializeField] private bool fitsInMouse;

    [Header("Sensor Plane (mm)")]
    [Tooltip("23_0: PAW3220 sensor array 795.6 x 795.6 um (Figure 3). 30 pixels (fixed) -> 26.5 um pixel. Was 0.9 (estimate).")]
    [SerializeField] private Vector2 sensorSize = new Vector2(0.7956f, 0.7956f);
    [SerializeField] private Color sensorColor = new Color(0.05f, 0.35f, 0.45f, 1.0f);
    public enum SubSamples { Grid4x4 = 4, Grid8x8 = 8, Grid16x16 = 16 }
    [Tooltip("22_0: rays per pixel in ONE frame = N x N grid inside the pixel, one GPU thread per ray. 8 x 8 = 64, 16 x 16 = 256.")]
    [SerializeField] private SubSamples subSamplesPerSide = SubSamples.Grid8x8;
    [Tooltip("22_0 result: rays traced for the sensor in one frame (30 x 30 x N x N).")]
    [SerializeField] private int raysPerFrame;   // calculated - edits are ignored
    [SerializeField] private float sensorExposure = 1.0f;
    [Tooltip("25_0: most bounces of a ray in the main 3D view (was 8). 3 keeps nearly the same look and is much faster. The sensor image is not affected.")]
    [SerializeField, Range(1, 8)] private int mainViewBounces = 3;

    // 24_0 (stage 6.3): light that reaches the sensor without the clean path paper -> lens -> pinhole -> glass -> die.
    // 27_0: each object of the main 3D view can be hidden. DRAWING ONLY: the sensor image always uses every object
    // (lens, pinhole, housing, glass, surface, marks), so hiding one never changes the physics.
    [Header("Main View Objects (27_0, drawing only)")]
    [SerializeField] private bool showSurface = true;
    [Tooltip("Hides the marks in the main view only. The sensor still sees them (see Marks Active).")]
    [SerializeField] private bool showMarks = true;
    [SerializeField] private bool showGroundPlane = true;
    [SerializeField] private bool showLedBody = true;
    [Tooltip("The red stand-in glow of the window. The LED keeps lighting the surface when hidden.")]
    [SerializeField] private bool showLedGlow = true;
    [SerializeField] private bool showLens = true;
    [SerializeField] private bool showLensHolder = true;
    [SerializeField] private bool showHousingFloor = true;
    [Tooltip("The four walls and the light shield below them.")]
    [SerializeField] private bool showHousingWalls = true;
    [SerializeField] private bool showChipGlass = true;
    [Tooltip("The dark chip body above the glass (the top cover). Hide it to see the sensor from above.")]
    [SerializeField] private bool showSiliconDie = true;
    [SerializeField] private bool showSensorPlane = true;
    [Tooltip("The 30 x 30 sensor picture drawn on the sensor plane.")]
    [SerializeField] private bool showSensorImage = true;
    [SerializeField] private bool showSensorGrid = true;
    [Tooltip("Chief-ray arrows from the lens up to the sensor pixels.")]
    [SerializeField] private bool showArrowsUp = true;
    [Tooltip("Chief-ray arrows from the lens down to the surface.")]
    [SerializeField] private bool showArrowsDown = true;
    [SerializeField] private bool showAxes = true;

    // 31_0: the sensor case drawn like a real molded optical-mouse sensor package (user photo: grey molded body,
    // black base frame on the optical side, gold pins on two sides, mold dimples and laser marking on top, gold ring
    // around the aperture). DRAWING ONLY: the sensor image, stray light and every size check are unchanged.
    // The package style is REPRESENTATIVE: the PAW3220LU-TJDU sizes are kept, only the look comes from the photo.
    [Header("Sensor Case Look (31_0, drawing only)")]
    [Tooltip("ON: housing drawn as a real sensor package (grey molded plastic, black base, bevelled edges, gold aperture ring). OFF: plain matte black, as in 30_0.")]
    [SerializeField] private bool realCaseLook = true;
    [Tooltip("Closed top face with mold dimples and laser marking, flush with the chip top. Hide it to see the chip inside.")]
    [SerializeField] private bool showCaseTop = true;
    [Tooltip("4 gold pins on each X side, running up to the PCB. Drawing only: not in the mouse size or height checks.")]
    [SerializeField] private bool showCasePins = true;
    [Tooltip("Pin width (along Z). REPRESENTATIVE: photo pin scaled to this case size.")]
    [SerializeField, Min(0.01f)] private float pinWidthMM = 0.12f;
    [Tooltip("Pin metal thickness. REPRESENTATIVE.")]
    [SerializeField, Min(0.005f)] private float pinThicknessMM = 0.05f;
    [Tooltip("How far the pins stick out from the side walls before bending up.")]
    [SerializeField, Min(0.0f)] private float pinOutMM = 0.12f;
    [Tooltip("How far the pins rise above the case top (into the PCB room, 0.714 mm in the stack drawing).")]
    [SerializeField, Min(0.0f)] private float pinRiseMM = 0.40f;
    [Tooltip("Pin exit height below the case top.")]
    [SerializeField, Min(0.0f)] private float pinExitBelowTopMM = 0.12f;
    [Tooltip("Rounded look of the outer case edges (shading only, the box shape is unchanged).")]
    [SerializeField, Range(0.0f, 0.1f)] private float caseEdgeRoundMM = 0.05f;   // 34_0: real edge radius when Real Geometry is on

    // 32_0: the LED drawn like a real 1206 chip LED (3.2 x 1.6 mm): white substrate base with gold end terminals,
    // water-clear epoxy top, and inside it the gold pads, the small die and its bond wire, seen through the epoxy.
    // DRAWING ONLY: the light on the paper and the sensor image are unchanged (same point light, same beam).
    // The inside layout (pad shapes, die 0.30 mm, wire) is REPRESENTATIVE of this LED type: the datasheet does not draw it.
    [Header("LED Look (32_0, drawing only)")]
    [Tooltip("ON: LED drawn as a real chip LED (substrate, gold terminals, clear epoxy, die, bond wire). OFF: plain two-color box with a glowing disc, as in 31_0.")]
    [SerializeField] private bool realLedLook = true;
    [Tooltip("Brightness of the red glow on the die and around it (needs Show Led Glow). A real 850 nm LED is almost invisible to the eye: only a faint deep-red dot on the die. 0.3 = close to real, higher = easier to see.")]
    [SerializeField, Range(0.0f, 20.0f)] private float ledDieGlow = 3.0f;

    // 33_0: beauty renderer for the main view (phases 1-4: display pipeline, studio lighting, physical materials,
    // light transport). DRAWING ONLY: the sensor image and every physics result are unchanged.
    [System.Serializable]
    public class StudioLight
    {
        public bool on = true;
        [Tooltip("Direction the light sits in, seen from above: 0 = +X, 90 = +Z (the LED side).")]
        public float azimuthDeg;
        [Tooltip("Height angle above the paper.")]
        [Range(5.0f, 89.0f)] public float elevationDeg = 45.0f;
        [Tooltip("Distance from the sensor area to the light.")]
        [Min(1.0f)] public float distanceMM = 40.0f;
        [Tooltip("Side of the square light. Larger = softer shadows.")]
        [Min(0.1f)] public float sizeMM = 30.0f;
        [Min(0.0f)] public float intensity = 5.0f;
        [Tooltip("Color temperature: 3200 = warm, 5600 = daylight, 7500 = cool.")]
        [Range(2000.0f, 12000.0f)] public float kelvin = 5600.0f;
        public StudioLight() { }
        public StudioLight(float az, float el, float dist, float size, float inten, float k)
        { azimuthDeg = az; elevationDeg = el; distanceMM = dist; sizeMM = size; intensity = inten; kelvin = k; }
    }
    public enum ToneMapper { AgX = 0, ACES = 1, Reinhard = 2 }
    public enum Background { SolidColor = 0, Environment = 1 }

    [Header("Beauty Render - Quality (33_0, drawing only)")]
    [Tooltip("Camera rays per pixel in one frame. The picture keeps getting cleaner while nothing moves. 1-2 = fast, 4-8 = cleaner per frame but slower.")]
    [SerializeField, Range(1, 16)] private int samplesPerFrame = 2;
    [Tooltip("Most surface bounces of one light path. 1 = direct light only, 4-6 = full bounced light.")]
    [SerializeField, Range(1, 12)] private int pathBounces = 4;
    [Tooltip("ON: the paper fibers cast LED shadows in the main view (slow). OFF: the paper is lit without fiber shadows, as in 32_0.")]
    [SerializeField] private bool paperShadows = false;
    [Tooltip("Limit on the brightness one bounced path may add. Removes rare very bright speckles. Lower = cleaner but slightly darker bounced light.")]
    [SerializeField, Min(0.1f)] private float fireflyClamp = 20.0f;

    [Header("Beauty Render - Display (33_0)")]
    [Tooltip("AgX = the default look in Blender. ACES = film / car-render look, more contrast. Reinhard = the old curve.")]
    [SerializeField] private ToneMapper toneMapper = ToneMapper.AgX;
    [Tooltip("Picture brightness in stops: +1 = twice as bright, -1 = half.")]
    [SerializeField, Range(-6.0f, 6.0f)] private float exposureEV = 0.0f;
    [Tooltip("6500 = neutral. Lower makes the picture cooler (blue), higher makes it warmer.")]
    [SerializeField, Range(2500.0f, 12000.0f)] private float whiteBalanceK = 6500.0f;

    [Header("Beauty Render - Lighting (33_0)")]
    [Tooltip("Optional HDRI (equirectangular .hdr / .exr, Texture Shape 2D, Wrap Mode Repeat). Empty = built-in studio (soft box overhead, two side strips).")]
    [SerializeField] private Texture2D environmentMap;
    [SerializeField, Min(0.0f)] private float environmentIntensity = 1.0f;
    [SerializeField, Range(0.0f, 360.0f)] private float environmentRotationDeg = 0.0f;
    [Tooltip("What the camera sees where there is no object. The environment lights the scene and shows in reflections either way.")]
    [SerializeField] private Background background = Background.SolidColor;
    [SerializeField] private Color backdropColor = new Color(0.045f, 0.047f, 0.052f, 1.0f);
    [Tooltip("Base color of the ground plane under the paper.")]
    [SerializeField] private Color floorColor = new Color(0.20f, 0.20f, 0.21f, 1.0f);
    [Tooltip("Three soft square lights. They light the main view only: the sensor still sees only the LED. They are not drawn themselves, but show in reflections.")]
    [SerializeField] private bool studioLights = true;
    [SerializeField] private StudioLight keyLight  = new StudioLight(40.0f, 55.0f, 40.0f, 30.0f, 6.0f, 5600.0f);
    [SerializeField] private StudioLight fillLight = new StudioLight(-70.0f, 30.0f, 50.0f, 40.0f, 2.0f, 6500.0f);
    [SerializeField] private StudioLight rimLight  = new StudioLight(200.0f, 35.0f, 45.0f, 20.0f, 5.0f, 7500.0f);
    [Tooltip("Strength of the red stand-in light of the LED in the main view. 1 = same paper brightness as 32_0.")]
    [SerializeField, Min(0.0f)] private float ledViewStrength = 1.0f;

    [Header("Beauty Render - Materials (33_0)")]
    [Tooltip("Roughness: 0 = mirror, 1 = fully matte. Grey molded case. (38_0 Physical Case on: the mold texture sets it instead.)")]
    [SerializeField, Range(0.05f, 1.0f)] private float caseRoughness = 0.55f;
    [Tooltip("Gold pins and LED terminals (metal).")]
    [SerializeField, Range(0.05f, 1.0f)] private float goldRoughness = 0.25f;
    [Tooltip("Chip top (silicon die).")]
    [SerializeField, Range(0.05f, 1.0f)] private float dieRoughness = 0.20f;
    [Tooltip("Clear LED epoxy surface.")]
    [SerializeField, Range(0.05f, 1.0f)] private float epoxyRoughness = 0.06f;

    // 38_0: physical light, roadmap steps 1 + 2 (drawing only: the sensor image is unchanged)
    [Header("Beauty Render - Physical Light (38_0, drawing only)")]
    [Tooltip("ON: energy-correct reflection - height-correlated shadowing (Smith G2), light bounced between the micro-bumps of rough surfaces comes back (Kulla-Conty), and the matte part only gets the light the glossy layer did not reflect. OFF: the 37_0 reflection, for comparison.")]
    [SerializeField] private bool energyCompensation = true;
    [Tooltip("ON: light is traced at 3 real wavelengths per path (380-780 nm) and turned into color with the CIE 1931 curves. Colors mix as real spectra and clear parts can split colors (dispersion). OFF: plain RGB as in 37_0.")]
    [SerializeField] private bool spectralRendering = true;
    [Tooltip("Color temperature (K) of the blackbody light that RGB light colors are made from. 6504 = the sRGB white point. White always stays white; this only changes how colored lights and surfaces mix.")]
    [SerializeField, Range(2500.0f, 10000.0f)] private float spectralWhiteK = 6504.0f;
    [Tooltip("Dispersion of the clear parts (lens, holder, chip glass): Cauchy B in um^2, n(lambda) = n + B (1/lambda^2 - 1/0.5893^2). 0.0042 = BK7-like glass (Abbe 64), 0.0060 = PMMA / epoxy-like, 0 = off. Spectral mode only.")]
    [SerializeField, Range(0.0f, 0.02f)] private float glassDispersionB = 0.0042f;

    // 38_0: physical materials, roadmap steps 3-5 (drawing only: the sensor image is unchanged)
    [Header("Beauty Render - Chip Housing Physics (38_0 step 3, drawing only)")]
    [Tooltip("ON: the molded case is drawn from its physics: the mold texture (spark erosion, VDI 3400 grade) sets the roughness, exposed silica filler grains, laser marking engraved and rougher, gold pins / ring as real gold and the die as real silicon (measured optical constants). OFF: as 38_0 steps 1-2.")]
    [SerializeField] private bool physicalCase = true;
    [Tooltip("Mold surface finish as a VDI 3400 grade: Ra = 0.1 um x 10^(grade/20). 12 = Ra 0.4 um (semi-gloss), 24 = 1.6 um, 27 = 2.2 um (typical IC package), 30 = 3.2 um, 36 = 6.3 um (coarse matte).")]
    [SerializeField, Range(12.0f, 45.0f)] private float moldVdiGrade = 27.0f;
    [Tooltip("Lateral size of the mold texture (correlation length of the spark-erosion craters). With the grade it sets the slopes and so the gloss: slope rms = sqrt(2) x Rq / length, Rq = 1.25 x Ra. REPRESENTATIVE: 20 um.")]
    [SerializeField, Range(5.0f, 100.0f)] private float moldGrainUM = 20.0f;
    [Tooltip("Roughness of the resin skin itself, below 1 um (0 = mirror, 1 = matte). The mold texture adds to it.")]
    [SerializeField, Range(0.05f, 1.0f)] private float moldSkinRoughness = 0.30f;
    [Tooltip("Refractive index of the epoxy mold compound (epoxy + silica filler): 1.55-1.60.")]
    [SerializeField, Range(1.3f, 1.8f)] private float moldCompoundIndex = 1.57f;
    [Tooltip("Mean spacing of silica filler grains at the surface (filler d50 is 10-30 um in mold compounds).")]
    [SerializeField, Range(5.0f, 200.0f)] private float fillerSpacingUM = 30.0f;
    [Tooltip("Mean radius of an exposed filler grain.")]
    [SerializeField, Range(1.0f, 50.0f)] private float fillerRadiusUM = 6.0f;
    [Tooltip("Share of grains that break through the resin skin (lighter, smoother specks). 0 = none.")]
    [SerializeField, Range(0.0f, 1.0f)] private float fillerExposedShare = 0.35f;
    [Tooltip("How much lighter an exposed grain is than the grey compound (on the black compound: 0.3 x this).")]
    [SerializeField, Range(0.0f, 0.5f)] private float fillerBrightness = 0.12f;
    [Tooltip("Depth of the laser marking (typical 20-40 um). The stroke walls catch the light.")]
    [SerializeField, Range(0.0f, 100.0f)] private float laserMarkDepthUM = 25.0f;

    [Header("Beauty Render - LED Physics (38_0 step 4, drawing only)")]
    [Tooltip("ON: the LED epoxy is a real clear block: light refracts at its surface, reflects inside (total internal reflection), is absorbed a little, and lights the white ceramic, the gold pads and the die inside. The die glows with the LED spectrum. OFF: as 38_0 steps 1-2.")]
    [SerializeField] private bool ledClearVolume = true;
    [Tooltip("Peak wavelength of the LED light in the main view. The real LED emits at 850 nm, which the eye and a camera with an IR-cut filter do not see: set 850 for that look. 650 = visible deep-red stand-in (default), as bright on the paper as 37_0.")]
    [SerializeField, Range(380.0f, 950.0f)] private float ledViewPeakNm = 650.0f;
    [Tooltip("Width of the LED spectrum (full width at half maximum). Visible red LEDs 15-25 nm, 850 nm IR LEDs 30-50 nm.")]
    [SerializeField, Range(5.0f, 80.0f)] private float ledSpectrumFwhmNm = 20.0f;
    [Tooltip("Refractive index of the clear LED epoxy (1.50-1.55).")]
    [SerializeField, Range(1.3f, 1.8f)] private float ledEpoxyIndex = 1.50f;
    [Tooltip("Absorption of the epoxy at 450 nm, per mm (less toward red: slight yellowing). 0 = perfectly clear, 0.03 = new epoxy, 0.3 = aged.")]
    [SerializeField, Range(0.0f, 1.0f)] private float epoxyAbsorptionPerMM = 0.03f;
    [Tooltip("Side of the emitting die (square). REPRESENTATIVE: 0.30 mm.")]
    [SerializeField, Range(0.05f, 1.0f)] private float ledDieSizeMM = 0.30f;
    [Tooltip("ON: the die is as bright as the LED really is: its light leaving the epoxy matches the LED light on the paper. OFF: Led Die Glow sets it (display).")]
    [SerializeField] private bool physicalDieBrightness = true;

    [Header("Beauty Render - Paper Physics (38_0 step 5, drawing only)")]
    [Tooltip("ON: the paper is drawn from its physics: a thin cellulose gloss layer over the matte fiber body (total reflectance kept at the surface's measured value), fiber slopes averaged over each pixel (no flicker, right sheen at any distance), light spreading inside the paper in the main view too (the sensor's model, Surface Light), glossier ink, and optical brighteners (spectral mode). OFF: matte paper, as 38_0 steps 1-2.")]
    [SerializeField] private bool physicalPaper = true;
    [Tooltip("Roughness of the fiber surfaces themselves (0 = mirror, 1 = matte). The fiber slopes add to it.")]
    [SerializeField, Range(0.05f, 1.0f)] private float fiberSurfaceRoughness = 0.50f;
    [Tooltip("Refractive index of cellulose (1.53-1.56).")]
    [SerializeField, Range(1.3f, 1.8f)] private float celluloseIndex = 1.53f;
    [Tooltip("Roughness of the ink / toner film of the marks. Toner is fused plastic: glossier than the paper.")]
    [SerializeField, Range(0.05f, 1.0f)] private float inkRoughness = 0.35f;
    [Tooltip("Refractive index of the ink / toner film.")]
    [SerializeField, Range(1.3f, 1.8f)] private float inkIndex = 1.55f;
    [Tooltip("Optical brighteners (spectral mode only): extra blue radiance factor at 437 nm under daylight-like light, made from absorbed UV-violet light. Office paper 0.15-0.3, no brighteners 0. The LED (no UV-violet) does not excite them.")]
    [SerializeField, Range(0.0f, 0.5f)] private float brightenerStrength = 0.20f;

    [Header("Physical Materials Results (38_0, calculated - edits are ignored)")]
    [Tooltip("Mold texture Ra from the VDI 3400 grade.")]
    [SerializeField] private float moldRaResultUM;
    [Tooltip("Roughness of the molded case where the mold texture is smaller than a pixel (skin + texture slopes).")]
    [SerializeField] private float moldRoughnessResult;
    [Tooltip("Luminance of the LED light in the main view: 1 = same as 37_0, 0 = invisible (e.g. 850 nm).")]
    [SerializeField] private float ledViewLuminanceResult;
    [Tooltip("Paper fiber slope rms (per axis) from the height map: this sets the paper's gloss spread when averaged.")]
    [SerializeField] private float paperSlopeRmsResult;
    [Tooltip("Brightener quantum yield implied by Brightener Strength (absorbed share 0.8 at the 350 nm peak). Real brighteners: 0.5-0.8. Above 1 is not physical.")]
    [SerializeField] private float brightenerQuantumYieldResult;

    // 34_0 phase 5: geometry detail (drawing only)
    [Header("Beauty Render - Geometry (34_0, drawing only)")]
    [Tooltip("ON: the case shell, the LED body and the pins have real rounded edges (Case Edge Round is the radius). OFF: sharp boxes, as in 33_0.")]
    [SerializeField] private bool realGeometry = true;
    [Tooltip("Edge radius of the LED body. Molded chip LEDs have soft edges. REPRESENTATIVE.")]
    [SerializeField, Range(0.0f, 0.3f)] private float ledEdgeRoundMM = 0.04f;
    [Tooltip("Pin edge radius as a share of the pin thickness (1 = fully round wire).")]
    [SerializeField, Range(0.0f, 1.0f)] private float pinRoundness = 0.8f;
    [Tooltip("ON: real characters laser-marked on the case top. OFF: dot pattern, as in 31_0.")]
    [SerializeField] private bool realMarkingText = true;
    [Tooltip("Marking, line 1 (A-Z, 0-9, '-', '.', space). Your text: the real PAW3220 marking is not published.")]
    [SerializeField] private string markingLine1 = "PAW3220";
    [Tooltip("Marking, line 2.")]
    [SerializeField] private string markingLine2 = "LU-TJDU";
    [Tooltip("Circuit board above the chip (green solder mask, copper traces, white outline, gold pads where the pins go through). It blocks studio light from above, so the scene under it gets darker.")]
    [SerializeField] private bool showPcb = false;
    [Tooltip("Board width (X) x depth (Z), centered on the chip.")]
    [SerializeField] private Vector2 pcbSizeMM = new Vector2(12.0f, 12.0f);
    [Tooltip("Board thickness. The PCB room in the stack drawing is 0.714 mm.")]
    [SerializeField, Min(0.05f)] private float pcbThicknessMM = 0.6f;
    [Tooltip("Air between the case top and the board underside.")]
    [SerializeField, Min(0.0f)] private float pcbGapMM = 0.05f;

    // 34_0 phase 6: camera and picture effects (drawing only)
    [Header("Beauty Render - Camera (34_0, drawing only)")]
    [Tooltip("ON: a real camera lens, sharp only at the focus distance, as in a macro photo.")]
    [SerializeField] private bool depthOfField = true;
    [Tooltip("Camera lens opening. Larger = shallower focus. 0.2 = almost all sharp, 1-2 = very shallow.")]
    [SerializeField, Range(0.0f, 5.0f)] private float apertureDiameterMM = 0.6f;
    [Tooltip("ON: focus on whatever is at the center of the screen. OFF: use Focus Distance.")]
    [SerializeField] private bool autoFocus = true;
    [Tooltip("Distance from the camera to the sharp plane (when Auto Focus is off).")]
    [SerializeField, Min(0.01f)] private float focusDistanceMM = 20.0f;
    [Tooltip("Soft glow around very bright spots (LED die, highlights on gold). 0 = off.")]
    [SerializeField, Range(0.0f, 1.0f)] private float bloomStrength = 0.10f;
    [Tooltip("How bright a spot must be (after exposure) before it glows. Lower = more glow.")]
    [SerializeField, Range(0.0f, 10.0f)] private float bloomThreshold = 1.5f;
    [Tooltip("Darker picture corners, as in a real lens. 0 = off.")]
    [SerializeField, Range(0.0f, 1.0f)] private float vignette = 0.25f;
    [Tooltip("Red / blue color fringe toward the picture corners, in pixels. 0 = off, 1-3 = subtle.")]
    [SerializeField, Range(0.0f, 8.0f)] private float chromaticAberration = 0.0f;

    // 35_0 phase 7: clean pictures and speed (drawing only)
    public enum PreviewScale { Full = 1, Half = 2, Quarter = 4 }
    [Header("Beauty Render - Clean Picture (35_0, drawing only)")]
    [Tooltip("ON: removes the grain. Edges, text and printed patterns stay sharp; only the lighting noise is smoothed. It fades out by itself as the picture gets clean.")]
    [SerializeField] private bool denoise = true;
    [Tooltip("1 = normal. Higher = smoother but may soften fine shading. Lower = keeps more grain.")]
    [SerializeField, Range(0.1f, 4.0f)] private float denoiseStrength = 1.0f;
    [Tooltip("Number of filter passes (each one twice as wide). 4 = good default, 5 = smoothest.")]
    [SerializeField, Range(1, 5)] private int denoisePasses = 4;
    [Tooltip("ON: while the camera or the mouse moves, render fast (1 ray per pixel block, fewer bounces). When everything is still, full quality starts.")]
    [SerializeField] private bool fastPreviewWhileMoving = true;
    [Tooltip("Picture resolution while moving.")]
    [SerializeField] private PreviewScale previewResolution = PreviewScale.Half;
    [Tooltip("Light bounces while moving.")]
    [SerializeField, Range(1, 12)] private int previewBounces = 2;
    [Tooltip("How long everything must be still before full quality starts (seconds).")]
    [SerializeField, Range(0.0f, 2.0f)] private float stillDelaySec = 0.15f;
    [Tooltip("Shows the mode, the sample count and screenshot messages in the top left corner of the Game view.")]
    [SerializeField] private bool showStats = true;

    [Header("Beauty Render - Screenshot (35_0)")]
    [Tooltip("Press this key in Play mode (or use the component menu: Save Beauty Screenshot). The picture is saved when it reaches Screenshot Samples, so keep the camera still.")]
    [SerializeField] private KeyCode screenshotKey = KeyCode.F12;
    [Tooltip("Camera rays per pixel before the picture is saved. 256 = quick, 1024 = very clean.")]
    [SerializeField, Min(1)] private int screenshotSamples = 512;
    [Tooltip("Also save the full-range picture (before the tone curve) as .exr, for editing in Blender / Photoshop.")]
    [SerializeField] private bool saveExr = false;

    // 40_0: roadmap steps 6-10 (drawing only: the sensor image and every physics result are unchanged)
    [Header("Beauty Render - Light Sampling (40_0 step 6, drawing only)")]
    [Tooltip("ON: the environment (HDRI or built-in studio) is a light: directions toward it are drawn in proportion to its brightness and weighted against bounce rays (multiple importance sampling). Much less grain from small bright parts of the environment. OFF: only bounce rays find it, as in 39_0.")]
    [SerializeField] private bool environmentSampling = true;
    [Tooltip("ON: studio lights are picked in proportion to their power (brightness x area). OFF: equally often, as in 39_0.")]
    [SerializeField] private bool studioLightsByPower = true;
    [Tooltip("ON: the LED light leaves from its whole round window (LED Window Radius): soft shadow edges on the paper fibers. OFF: from the window center, as in 39_0.")]
    [SerializeField] private bool ledAreaLight = true;
    [Tooltip("40_0 result: state of the environment table used for sampling.")]
    [SerializeField] private string environmentTableStatus = "";

    [Header("Beauty Render - Texture Filtering (40_0 step 7, drawing only)")]
    [Tooltip("ON: every path carries a ray cone - its pixel footprint, widening with distance and with each rough bounce - so the paper ink, fiber slopes, case marking and mold texture are averaged right at every distance and in reflections (gold pads, silicon die). OFF: the 38_0 footprint (camera paths only).")]
    [SerializeField] private bool rayCones = true;

    [Header("Beauty Render - Physical Camera (40_0 step 8, drawing only)")]
    [Tooltip("ON: exposure and lens come from the Unity Camera's Physical Camera settings (turn on Physical Camera in the Camera component): f-number, shutter, ISO, focal length, focus distance. Exposure follows EV100 with the working f-number at the focus distance (close-up darkening), Exposure EV becomes exposure compensation, and the depth of field uses the real entrance pupil (focal length / f-number). OFF: as in 39_0.")]
    [SerializeField] private bool physicalCamera = false;
    [Tooltip("Luminance (cd/m2) of a rendered value of 1.0: links the renderer's light units to the real exposure. 100 = a white paper under ordinary room light reads about 1.")]
    [SerializeField, Min(0.001f)] private float sceneNitsPerUnit = 100.0f;
    [Tooltip("ON: the picture is taken by a camera sensor: Bayer color filters (RGGB), photon shot noise, read noise, clipping at full well and an ADC, then demosaiced (Malvar-He-Cutler) and shown through the sRGB camera curve (Tone Mapper is not used).")]
    [SerializeField] private bool cameraSensor = false;
    [Tooltip("Electrons one photosite holds at base ISO. Typical: 6 000 (phone) to 60 000 (full frame).")]
    [SerializeField, Min(100.0f)] private float fullWellElectrons = 30000.0f;
    [Tooltip("Read noise in electrons. Typical: 1.5 - 5.")]
    [SerializeField, Min(0.0f)] private float readNoiseElectrons = 3.0f;
    [Tooltip("ISO at which the full well fills the ADC exactly.")]
    [SerializeField, Min(1.0f)] private float baseIso = 100.0f;
    [Tooltip("ISO when Physical Camera is off (with it on, the Camera's ISO is used).")]
    [SerializeField, Min(1.0f)] private float sensorIso = 100.0f;
    [Tooltip("ADC bits.")]
    [SerializeField, Range(8, 16)] private int adcBits = 12;
    [Tooltip("The noise pattern of this photo. Another number = another shot.")]
    [SerializeField] private int noiseSeed = 1;
    [Tooltip("40_0 result: the physical camera's exposure.")]
    [SerializeField] private string physicalCameraResult = "";

    [Header("Beauty Render - Denoiser Guides (40_0 step 9, drawing only)")]
    [Tooltip("ON: the denoiser's normal, distance and color guides come from the first rough surface along the camera ray, through the lens, chip glass, LED epoxy and polished metal, so what is seen through or in them stays sharp. OFF: the first surface, as in 35_0.")]
    [SerializeField] private bool guidesThroughClear = true;
    [Tooltip("ON: each pixel is smoothed only as much as its own remaining noise (measured from its samples). OFF: one strength for the whole picture, as in 35_0.")]
    [SerializeField] private bool perPixelNoise = true;

    public enum PhotoView { Off = 0, Split = 1, Blend = 2, Difference = 3 }
    [Header("Validation (40_0 step 10, drawing only)")]
    [Tooltip("A real photo of the same view (same camera position and lens). It is stretched to the picture. Component menu 'Compare With Photo' gives the numbers (Play mode).")]
    [SerializeField] private Texture2D referencePhoto;
    [SerializeField] private PhotoView photoView = PhotoView.Off;
    [Tooltip("Split: where the line is (render left, photo right). Blend: share of the photo.")]
    [SerializeField, Range(0.0f, 1.0f)] private float photoSplit = 0.5f;
    [Tooltip("Difference view: gain.")]
    [SerializeField, Range(1.0f, 20.0f)] private float differenceGain = 4.0f;
    [Tooltip("ON: the photo holds linear values (.exr / .hdr from a raw converter): it goes through the same tone curve as the render, after Photo Exposure EV. OFF: a normal photo (JPEG / PNG, display values).")]
    [SerializeField] private bool photoIsLinear = false;
    [SerializeField, Range(-8.0f, 8.0f)] private float photoExposureEV = 0.0f;
    [Tooltip("ON: white furnace test. Every surface becomes white (metals reflect 100 %), the lights, overlays and epoxy absorption are off, and the environment is a uniform 1. With Energy Compensation on, the converged picture must be 1 everywhere; the view shows the error (green = 1, red = above, blue = below, full color at 10 %). Turn Denoise off for a strict test. Component menu 'Measure Furnace Test' gives the numbers (Play mode).")]
    [SerializeField] private bool furnaceTest = false;
    [Header("Validation Results (calculated - edits are ignored)")]
    [SerializeField] private string photoComparison = "";
    [SerializeField] private float suggestedExposureEV;
    [SerializeField] private Vector3 suggestedWhiteGain = Vector3.one;
    [SerializeField] private float meanAbsError255;
    [SerializeField] private float psnrDb;
    [SerializeField] private float ssim;
    [SerializeField] private string furnaceResult = "";

    // 41_0: measured inputs (drawing only: the sensor image and every physics result are unchanged)
    [Header("Measured Spectra (41_0, drawing only, Spectral Rendering on)")]
    [Tooltip("ON: the paper's reflectance comes from the curve below (wavelength 380-780 nm, reflectance 0..1) instead of its RGB value. Measure it with a spectrophotometer, UV excluded (ISO 2469, D65 UV-cut): the brighteners' absorption is then in the curve and only their blue emission is added. Needs Paper Physics on. The default curve is a typical office paper: ESTIMATE.")]
    [SerializeField] private bool measuredPaper = false;
    [SerializeField] private AnimationCurve paperReflectanceCurve = Curve41(380, 0.55f, 400, 0.62f, 420, 0.74f, 440, 0.82f, 460, 0.85f, 500, 0.86f, 600, 0.87f, 700, 0.88f, 780, 0.88f);
    [Tooltip("ON: the ink / toner marks on the paper use the curve below. Default: carbon-black toner, about 0.06 and flat: ESTIMATE.")]
    [SerializeField] private bool measuredInk = false;
    [SerializeField] private AnimationCurve inkReflectanceCurve = Curve41(380, 0.06f, 780, 0.06f);
    [Tooltip("ON: the grey molded compound of the case uses the curve below (its spectrum and level); grains, marking and the black base keep their brightness relative to it. The default line equals the RGB grey used so far.")]
    [SerializeField] private bool measuredCase = false;
    [SerializeField] private AnimationCurve caseReflectanceCurve = Curve41(380, 0.4086f, 780, 0.4086f);

    [Header("Camera Response (41_0, drawing only, Spectral Rendering on)")]
    [Tooltip("ON: the picture is what a camera's own color filters record (the R, G, B spectral sensitivities below), turned into sRGB by a 3 x 3 color matrix fitted so plain RGB colors stay the same; measured spectra then show this camera's real color differences. Use the curves of the camera that takes the reference photo (published data for the model, or measured). The defaults are a generic camera: ESTIMATE.")]
    [SerializeField] private bool cameraResponse = false;
    [SerializeField] private AnimationCurve cameraRedCurve = Curve41(380, 0.0f, 420, 0.04f, 450, 0.06f, 480, 0.02f, 540, 0.05f, 570, 0.40f, 600, 1.0f, 630, 0.75f, 660, 0.25f, 690, 0.03f, 720, 0.0f, 780, 0.0f);
    [SerializeField] private AnimationCurve cameraGreenCurve = Curve41(380, 0.0f, 420, 0.02f, 460, 0.12f, 490, 0.55f, 530, 1.0f, 560, 0.85f, 590, 0.35f, 620, 0.08f, 660, 0.01f, 700, 0.0f, 780, 0.0f);
    [SerializeField] private AnimationCurve cameraBlueCurve = Curve41(380, 0.05f, 400, 0.30f, 430, 0.80f, 460, 1.0f, 490, 0.65f, 520, 0.22f, 550, 0.05f, 580, 0.01f, 620, 0.0f, 780, 0.0f);
    [Tooltip("41_0 result: the camera's raw response to the white light and the fitted color matrix.")]
    [SerializeField] private string cameraResponseResult = "";

    [Header("Silicon Die Films (41_0, drawing only)")]
    [Tooltip("ON: the silicon die carries its passivation films - silicon nitride on top of silicon dioxide - and the light reflected at their faces interferes (Airy summation per wavelength, both polarizations), which gives real dies their color bands. The die faces the lens: it shows through the lens or with the case hidden. Spectral Rendering gives the true colors; RGB mode uses 3 wavelengths. Needs Case Physics on.")]
    [SerializeField] private bool dieFilms = true;
    [Tooltip("Silicon dioxide thickness (nm). Typical passivation: 300-1500. ESTIMATE.")]
    [SerializeField, Range(0.0f, 3000.0f)] private float dieOxideNM = 600.0f;
    [Tooltip("Silicon nitride thickness (nm), on top of the oxide. Typical: 300-1000. ESTIMATE.")]
    [SerializeField, Range(0.0f, 3000.0f)] private float dieNitrideNM = 500.0f;
    [Tooltip("Film thickness variation across the die (share). Uneven films give the color bands. ESTIMATE.")]
    [SerializeField, Range(0.0f, 0.2f)] private float dieFilmVariation = 0.03f;

    [System.Serializable]
    public class CompareRegion
    {
        public string name = "Region";
        [Tooltip("Area as shares of the picture: x and y from the bottom-left corner, width, height.")]
        public Rect area = new Rect(0.4f, 0.4f, 0.2f, 0.2f);
        public CompareRegion() { }
        public CompareRegion(string n, Rect a) { name = n; area = a; }
    }
    [Header("Validation Regions (41_0)")]
    [Tooltip("Areas that 'Compare With Photo' compares one by one: mean color difference (CIEDE2000) and brightness ratio. Put one on the paper, one on the case top, one on the ink, and so on. They are outlined over the Game view while a Reference Photo is set.")]
    [SerializeField] private CompareRegion[] compareRegions = { new CompareRegion("Paper", new Rect(0.05f, 0.05f, 0.25f, 0.20f)), new CompareRegion("Case top", new Rect(0.40f, 0.55f, 0.20f, 0.15f)) };
    [SerializeField] private bool showCompareRegions = true;
    [Tooltip("41_0 result, per region: CIEDE2000 between the mean colors (below 1: not visible, 1-2: close, above 3: clearly different), lightness L*, and photo / render brightness.")]
    [SerializeField] private string regionComparison = "";

    // 36_0: movable light (drawing only: the sensor image still sees only the LED)
    public enum MovableLightMode { Off, Position, FollowObject, Orbit }
    [Header("Movable Light (36_0; spot and directional 37_0; drawing only)")]
    [Tooltip("Off. Position = the position below (arrow keys and Page Up / Page Down move it in Play mode). Follow Object = follows the object below: drag it in the Scene view. Orbit = circles the sensor by itself.")]
    [SerializeField] private MovableLightMode movableLight = MovableLightMode.Position;
    public enum MovableLightType { Spot, Directional, PointBall }
    public enum SpotAim { AtAimPoint, ObjectRotation, Angles }
    [Tooltip("Spot = a lamp that sends light only inside a cone (like a stage spotlight). Directional = parallel light from one direction, like the sun. Point Ball = the glowing ball of 36_0, light in every direction.")]
    [SerializeField] private MovableLightType lightType = MovableLightType.Spot;
    [Tooltip("ON: the scene is lit by this light only (environment and studio lights off). The device LED keeps its own red light: set Led View Strength to 0 to remove it too. OFF: this light is added to the others.")]
    [SerializeField] private bool spotlightOnly = true;
    [Tooltip("Where the spot / directional light points. At Aim Point = always at the point below, wherever the light moves. Object Rotation = the forward (blue Z) arrow of the Light Object: rotate it in the Scene view (Follow Object mode). Angles = the yaw and pitch below.")]
    [SerializeField] private SpotAim spotAim = SpotAim.AtAimPoint;
    [Tooltip("At Aim Point: the point the light aims at, from the paper spot under the sensor at the start (Y = height). (0, 1, 0) = the middle of the chip stack.")]
    [SerializeField] private Vector3 aimPointMM = new Vector3(0.0f, 1.0f, 0.0f);
    [Tooltip("Angles: turn around the vertical axis. 0 = toward +Z, 90 = toward +X.")]
    [SerializeField, Range(-180.0f, 180.0f)] private float aimYawDeg = 0.0f;
    [Tooltip("Angles: up / down. -90 = straight down, 0 = level.")]
    [SerializeField, Range(-90.0f, 90.0f)] private float aimPitchDeg = -45.0f;
    [Tooltip("Spot: full cone angle (as the Spot Angle of a Unity light). Smaller = a tighter pool of light.")]
    [SerializeField, Range(1.0f, 170.0f)] private float spotAngleDeg = 30.0f;
    [Tooltip("Spot: how much of the cone fades out toward its edge. 0 = hard edge, 1 = fades all the way from the center.")]
    [SerializeField, Range(0.0f, 1.0f)] private float spotSoftEdge = 0.25f;
    [Tooltip("Directional: angular size of the light. 0.5 = sharp shadows like the sun, 5 or more = soft shadows like an overcast sky window.")]
    [SerializeField, Range(0.01f, 30.0f)] private float directionalSoftnessDeg = 1.0f;
    [Tooltip("Position mode: X, height above the paper (Y), Z, measured from the paper spot under the sensor at the start.")]
    [SerializeField] private Vector3 lightPositionMM = new Vector3(-8.0f, 10.0f, -6.0f);
    [Tooltip("Follow Object mode: any GameObject (an empty one is fine). Use the component menu 'Create Movable Light Object' to make one.")]
    [SerializeField] private Transform lightObject;
    [Tooltip("Orbit mode: distance from the sensor axis.")]
    [SerializeField, Min(0.1f)] private float orbitRadiusMM = 12.0f;
    [Tooltip("Orbit mode: height above the paper.")]
    [SerializeField] private float orbitHeightMM = 8.0f;
    [Tooltip("Orbit mode: degrees per second. Negative = the other way.")]
    [SerializeField] private float orbitSpeedDegPerSec = 30.0f;
    [Tooltip("Spot: diameter of the lamp lens. Point Ball: diameter of the ball. Larger = softer shadows and broader highlights; the brightness on the parts stays the same. (Directional: see Directional Softness.)")]
    [SerializeField, Range(0.05f, 10.0f)] private float lightSizeMM = 1.0f;
    [Tooltip("Brightness. Spot and Point Ball: light falls off with distance squared, as a real lamp (8 = about as bright as the studio key light at 14-20 mm). Directional: same brightness everywhere, equal to a spot of the same value 14 mm away.")]
    [SerializeField, Min(0.0f)] private float movableLightIntensity = 8.0f;
    [Tooltip("Color temperature: 2700 = warm bulb, 5600 = daylight, 9000 = cool blue.")]
    [SerializeField, Range(1500.0f, 12000.0f)] private float lightKelvin = 5600.0f;
    [Tooltip("ON: the camera sees the lamp (the glowing ball, or the spot lens in its dark rim, bright only from inside the cone). OFF: only its light.")]
    [SerializeField] private bool showLightBall = true;
    [Tooltip("Position mode, in Play mode: arrow keys move the light along X / Z, Page Up / Page Down move it up / down.")]
    [SerializeField] private bool moveLightWithKeys = true;
    [Tooltip("Speed of the arrow-key movement.")]
    [SerializeField, Min(0.1f)] private float lightKeySpeedMMPerSec = 10.0f;

    [Tooltip("33_0 result: camera rays added to each pixel since the view last changed.")]
    [SerializeField] private int samplesAccumulated;   // calculated - edits are ignored

    // 30_0 (stage 7): how light behaves inside the paper
    [Header("Surface Light (30_0, stage 7)")]
    [Tooltip("ON: light that enters the paper comes back out a little to the side, as in real paper. OFF: as in 29_0.")]
    [SerializeField] private bool useSpread = true;
    [Tooltip("Mean distance light travels inside the paper before coming back out (exponential). 0.07 mm = plain paper: Arney et al., J. Imaging Sci. Technol. 43(4) 1999, Table I, kp = 0.23-0.29 mm (wavelength independent), converted with d = kp x sqrt(3) / (2 pi). Paper value: set your own for other surfaces.")]
    [SerializeField, Range(0.0f, 0.5f)] private float spreadDistanceMM = 0.07f;
    [Tooltip("30_0 result: spread distance in sensor pixels.")]
    [SerializeField] private float spreadInPixels;   // calculated - edits are ignored

    [Header("Stray Light (24_0, stage 6.3)")]
    [Tooltip("Matte reflectance of the black housing at 850 nm. 0.04 = carbon black, near-infrared reflectance 0.04 (LBNL Cool Colors pigment database, lamp black; paints with carbon black: 4-5 % total solar reflectance). Only true for carbon-black plastic: black DYES can be bright or clear at 850 nm.")]
    [SerializeField, Range(0.0f, 1.0f)] private float housingIrReflectance = 0.04f;
    [Tooltip("Housing bounces followed for stray light. 0 = off (housing is pure black, as in 23_0).")]
    [SerializeField, Range(0, 2)] private int strayBounces = 1;
    [Tooltip("25_0: trace the stray ray every N frames, keep the last value in between. 1 = every frame (full fidelity). 2-4 = faster; the stray haze changes slowly, so it looks the same.")]
    [SerializeField, Range(1, 8)] private int strayEveryNFrames = 1;
    [Tooltip("ON: each lens face reflects or passes each ray at random (Fresnel), so reflections inside the lens reach the sensor as ghosts. OFF: the ray is only weakened (as in 23_0).")]
    [SerializeField] private bool lensGhosts = true;
    [Tooltip("ON: slanted rays bring less light to the outer pixels (cos^4 law). OFF: as in 23_0.")]
    [SerializeField] private bool naturalFalloff = true;
    public enum SensorView { AllLight = 0, CleanOnly = 1, StrayOnly = 2 }
    [Tooltip("What the sensor image shows. Stray Only is faint: raise Sensor Exposure to see it.")]
    [SerializeField] private SensorView sensorView = SensorView.AllLight;

    [Header("Stray Light Results (calculated - edits are ignored)")]
    [SerializeField] private float strayLightPct;            // stray / (clean + stray), whole sensor, measured on the sensor image
    [SerializeField] private float naturalFalloffEdgePct;    // cos^4 at the sensor edge, % of the center
    [SerializeField] private float naturalFalloffCornerPct;  // cos^4 at the sensor corner
    [SerializeField, Range(0.0f, 1.0f)] private float sensorOpacity = 0.35f;

    [Header("Sensor Grid")]
    [Tooltip("Fixed at 30 x 30 by the project. Do not change.")]
    [SerializeField] private Vector2Int gridCells = new Vector2Int(30, 30);
    [SerializeField, Range(0.0f, 0.5f)] private float gridLineWidth = 0.06f;
    [SerializeField] private Color gridLineColor = new Color(0.45f, 0.80f, 0.90f, 1.0f);
    [SerializeField, Range(0.0f, 0.5f)] private float borderWidth = 0.12f;
    [SerializeField] private Color borderColor = new Color(0.85f, 0.95f, 1.0f, 1.0f);

    [Header("Surface (drag a Mouse Surface file here)")]
    [Tooltip("Center of the surface. Its Y is the mean height of the surface.")]
    [SerializeField] private Vector3 patchCenter = new Vector3(0.0f, -1.0f, 0.0f);
    [SerializeField] private float patchSize = 10.0f;
    [Tooltip("The surface under the mouse. Create one with right-click in the Project panel > Create > Mouse Surface. Empty = white office paper with default values.")]
    [SerializeField] private Surface_SimulationSensor_Base_1_0 surface;

    // 20_0: test marks painted on top of ANY surface (flat ink: the height map is unchanged, only the reflectance).
    // They are placed inside the patch the sensor sees, around Mouse Start XZ, so they are all in view at the start.
    [Header("Surface Marks (20_0, works on every surface)")]
    [Tooltip("27_0: physics. OFF removes the marks from the surface for the sensor too. To only hide them in the main view, use Main View Objects > Show Marks.")]
    [SerializeField] private bool marksActive = true;
    [Tooltip("Number of marks. Shapes cycle: dot, cross, line, square, then random.")]
    [SerializeField, Range(1, 8)] private int markCount = 4;
    [Tooltip("1 = dot 0.12 mm, cross 0.18 mm, line 0.24 mm, square 0.15 mm (pixel = 0.03 mm).")]
    [SerializeField, Range(0.25f, 3.0f)] private float markSizeScale = 1.0f;
    [Tooltip("Line width of the cross, line and square (just over 1 pixel).")]
    [SerializeField, Range(0.008f, 0.2f)] private float markLineWidthMM = 0.04f;
    [Tooltip("21_0: groups of marks in each 4.096 mm tile, placed along the diagonal, Tile / Groups apart. Group 1 sits under the sensor at the start.")]
    [SerializeField, Range(1, 4)] private int groupsPerTile = 3;
    [Tooltip("Same seed = same positions and angles every run. Group g uses Seed + g.")]
    [SerializeField] private int markSeed = 3220;
    [Tooltip("ESTIMATE: reflectance of carbon-black toner at 850 nm (dark). Not yet from a published value.")]
    [SerializeField, Range(0.0f, 1.0f)] private float markReflectance = 0.05f;

    [Header("Surface Marks Results (calculated - edits are ignored)")]
    // 37_0 fix: one block of text (one mark per line) instead of a list. A list makes the Inspector build a list view,
    // which in Unity 2022.3 can fail after scripts reload (Play) and then flood the Console with
    // "SerializedObject of SerializedProperty has been Disposed".
    [SerializeField, TextArea(2, 12)] private string markList;   // shape and center (X, Z in mm)

    [Header("Surface Results (calculated - edits are ignored)")]
    [SerializeField] private string surfaceInUse;
    [SerializeField] private float surfaceHeightMinMM;
    [SerializeField] private float surfaceHeightMaxMM;
    [SerializeField] private float surfaceRoughnessRmsMM;
    [SerializeField] private float surfaceReflectance;

    [Header("Chief-ray Vectors (mm)")]
    [SerializeField, Min(0.0f)] private float vectorThicknessMM = 0.003f;

    [Header("Performance Optimization")]
    [SerializeField] private float intensityClamp = 5000.0f;

    // Scale of the scene: 1 scene unit = 10 mm (1 cm).
    // Every value in the Inspector is in mm. It is converted to scene units once, when sent to the shader.
    private const float MmToUnit = 0.1f;

    private Camera _camera;
    private RenderTexture _targetBuffer;
    private RenderTexture _accumulationBuffer;
    private RenderTexture _sensorImage;
    private int _currentSample = 0;
    private int _sensorSample = 0;
    private Vector2 _lastMousePos;
    private bool _hasLastMousePos = false;
    private float _lensD, _lensH, _lensDelta;
    private float _so, _si;   // surface to front principal plane, rear principal plane to sensor (equal at 1:1)

    // 15_0 surface: the height map comes from the Surface file.
    private Surface_SimulationSensor_Base_1_0 _defaultSurface;   // used when the slot is empty
    private Surface_SimulationSensor_Base_1_0 _lastSurface;
    private int _lastSurfaceVersion = -1;
    private Texture2D _surfaceTex;
    private Texture2D _markTex;          // 20_0: mark coverage, 0 = surface, 1 = full ink (same tile as the height map)
    private bool _marksDirty = true;
    private bool _strayReadPending;      // 24_0
    private Vector4 _vigKeyA = new Vector4(-1, -1, -1, -1), _vigKeyB, _vigKeyC;   // 26_0: inputs of the last vignetting check
    private float _glassShift;           // 23_0: focus shift actually applied (0 when Refocus For Glass is off)

    // 46_0 LED frames, relative to the paper spot under the lens (mm): the light at the pipe exit, the body on the pipe face
    private Vector3 _ledLightRel = new Vector3(0.0f, 4.35f, 7.85f);
    private Vector3 _ledAim = new Vector3(0.0f, -0.4847f, -0.8747f);
    private Vector3 _ledAxisL = Vector3.right;
    private Vector3 _ledBodyWinRel = new Vector3(0.0f, 7.63f, 16.26f);
    private Vector3 _ledBodyAim = new Vector3(0.0f, -0.3134f, -0.9496f);
    private Vector3 _ledBodyAxisW = new Vector3(0.0f, -0.9496f, 0.3134f);

    private void Start()
    {
        _camera = GetComponent<Camera>();
    }

    // One-time update: components saved before this version keep their old LED size, because the
    // script defaults only apply to new components. This writes the 0603 values once, then never again.
    private void ApplyLedSizeUpdate()
    {
        if (ledSizeVersion >= 1) return;
        ledBodySizeMM = new Vector3(1.60f, 0.80f, 0.60f);
        ledBaseMM = 0.25f;
        ledWindowRadiusMM = 0.30f;
        ledEdgeRoundMM = 0.04f;
        ledSizeVersion = 1;
    }

    private void OnValidate()
    {
        ApplyLedSizeUpdate();
        _currentSample = 0;
        _sensorSample = 0;
        UpdateLensDesign();
        UpdateLedDesign();
        _marksDirty = true;
#if UNITY_EDITOR
        // 39_0: fill empty compute-file slots with the 39_0 files in the Assets folder
        if (traceShader == null) traceShader = LoadCompute45("Trace");
        if (sensorShader == null) sensorShader = LoadCompute45("Sensor");
        if (postShader == null) postShader = LoadCompute45("Post");
        if (focusShader == null) focusShader = LoadCompute45("Focus");
        if (denoiseShader == null) denoiseShader = LoadCompute45("Denoise");
#endif
    }

#if UNITY_EDITOR
    private static ComputeShader LoadCompute45(string part)
    {
        return UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/SimulationSensor_46_0/Compu_SimulationSensor_46_0_" + part + ".compute");
    }
#endif

    // 20_0: paints the marks into a coverage map with the same tile and texel as the surface height map.
    // Texel i covers the scene from i x TexelMM to (i + 1) x TexelMM (mm), repeated every TileMM, like the height map.
    private void EnsureMarks()
    {
        if (!_marksDirty && _markTex != null) return;
        _marksDirty = false;
        _sensorSample = 0;
        _currentSample = 0;

        int n = Surface_SimulationSensor_Base_1_0.Texels;
        float texel = Surface_SimulationSensor_Base_1_0.TexelMM;
        float[] cov = new float[n * n];

        int count = Mathf.Clamp(markCount, 1, 8);
        int groups = Mathf.Clamp(groupsPerTile, 1, 4);
        float spacing = Surface_SimulationSensor_Base_1_0.TileMM / groups;   // 21_0: diagonal step between groups (mm)
        int cells = Mathf.CeilToInt(Mathf.Sqrt(count));               // marks go in a cells x cells grid, so they never overlap
        float field = Mathf.Min(fieldOfViewMM.x, fieldOfViewMM.y);
        if (field <= 0.0f) field = 0.9f;
        float margin = 0.06f;
        float cell = Mathf.Max(field - 2.0f * margin, 0.05f) / cells;
        float lw = Mathf.Max(markLineWidthMM, 0.004f);
        string[] marks = new string[count * groups];

        for (int g = 0; g < groups; g++)     // 21_0: one pass per group, each with its own seed and offset
        {
        var rng = new System.Random(markSeed + g);
        float gx = mouseStartXZ.x + g * spacing, gz = mouseStartXZ.y + g * spacing;

        // shuffled cell order, so the shapes land in random cells
        int[] order = new int[cells * cells];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        for (int i = order.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); int t = order[i]; order[i] = order[j]; order[j] = t; }

        string[] names = { "Dot", "Cross", "Line", "Square" };
        for (int m = 0; m < count; m++)
        {
            int shape = m < 4 ? m : rng.Next(4);
            float size = markSizeScale * (shape == 0 ? 0.12f : shape == 1 ? 0.18f : shape == 2 ? 0.24f : 0.15f);
            float reach = size * 0.75f + lw;                              // farthest painted point from the mark center
            int c = order[m];
            float cx0 = -field * 0.5f + margin + (c % cells + 0.5f) * cell;
            float cz0 = -field * 0.5f + margin + (c / cells + 0.5f) * cell;
            float jitter = Mathf.Max(cell * 0.5f - reach, 0.0f);         // random shift that keeps the mark in its cell
            float cx = gx + cx0 + ((float)rng.NextDouble() * 2.0f - 1.0f) * jitter;
            float cz = gz + cz0 + ((float)rng.NextDouble() * 2.0f - 1.0f) * jitter;
            float ang = shape == 0 ? 0.0f : (float)rng.NextDouble() * Mathf.PI;
            float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
            marks[g * count + m] = string.Format("G{5} {0}  X {1:F3}  Z {2:F3}  size {3:F3}  angle {4:F0} deg", names[shape], cx, cz, size, ang * Mathf.Rad2Deg, g + 1);

            int r = Mathf.CeilToInt(reach / texel) + 2;
            int ic = Mathf.FloorToInt(cx / texel), jc = Mathf.FloorToInt(cz / texel);
            for (int dj = -r; dj <= r; dj++)
                for (int di = -r; di <= r; di++)
                {
                    float px = (ic + di + 0.5f) * texel - cx, pz = (jc + dj + 0.5f) * texel - cz;
                    float u = ca * px + sa * pz, v = -sa * px + ca * pz;     // into the mark's own frame
                    float d;                                                 // distance from the painted region (<= 0 inside)
                    if (shape == 0) d = Mathf.Sqrt(u * u + v * v) - size * 0.5f;
                    else if (shape == 1) d = Mathf.Min(SegDist(u, v, size * 0.5f), SegDist(v, u, size * 0.5f)) - lw * 0.5f;
                    else if (shape == 2) d = SegDist(u, v, size * 0.5f) - lw * 0.5f;
                    else d = Mathf.Abs(Mathf.Max(Mathf.Abs(u), Mathf.Abs(v)) - size * 0.5f) - lw * 0.5f;
                    float a = Mathf.Clamp01(0.5f - d / texel);              // soft edge over one texel
                    if (a <= 0.0f) continue;
                    int k = WrapIndex(jc + dj, n) * n + WrapIndex(ic + di, n);
                    cov[k] = Mathf.Max(cov[k], a);
                }
        }
        }
        markList = string.Join("\n", marks);   // 37_0 fix: one line per mark

        if (_markTex == null)
            _markTex = new Texture2D(n, n, TextureFormat.RFloat, true, true)   // 40_0 step 7: with mips (the sensor reads mip 0 only)
            { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        _markTex.SetPixelData(cov, 0);
        _markTex.Apply(true);   // 40_0 step 7: rebuild the mips
    }

    // distance from (u, v) to the segment from (-half, 0) to (+half, 0)
    private static float SegDist(float u, float v, float half)
    {
        float du = Mathf.Max(Mathf.Abs(u) - half, 0.0f);
        return Mathf.Sqrt(du * du + v * v);
    }

    private static int WrapIndex(int i, int n) { return ((i % n) + n) % n; }

    // 15_0: gets the height map from the Surface file. Rebuilt only when the file or its values change.
    private void EnsureSurface()
    {
        Surface_SimulationSensor_Base_1_0 s = surface;
        if (s == null)
        {
            if (_defaultSurface == null) _defaultSurface = ScriptableObject.CreateInstance<Surface_SimulationSensor_Paper_1_0>();
            s = _defaultSurface;
        }
        if (s != _lastSurface || s.Version != _lastSurfaceVersion || _surfaceTex == null)
        {
            _sensorSample = 0;
            _currentSample = 0;
        }
        _surfaceTex = s.GetHeightMap(MmToUnit);
        _lastSurface = s;
        _lastSurfaceVersion = s.Version;

        surfaceInUse = (surface == null) ? "Paper (default, slot empty)" : s.name;
        surfaceHeightMinMM = s.HeightMinMM;
        surfaceHeightMaxMM = s.HeightMaxMM;
        surfaceRoughnessRmsMM = s.RoughnessRmsResultMM;
        surfaceReflectance = s.Reflectance;
    }

    private Vector2 ComputeMousePosition(float t)
    {
        float w = 2.0f * Mathf.PI * motionFrequencyHz;
        switch (motion)
        {
            case MouseMotion.Linear:
                return mouseStartXZ + motionAmplitude * Mathf.Sin(w * t);
            case MouseMotion.Circular:
                return mouseStartXZ + new Vector2(Mathf.Cos(w * t), Mathf.Sin(w * t)) * motionAmplitude.x;
            default:
                return mouseStartXZ;
        }
    }

    private bool SolveLens(float f, float a, out float R, out float d, out float h)
    {
        float n = Mathf.Max(refractiveIndex, 1.01f);
        float e = Mathf.Max(lensEdgeThicknessMM, 0.005f);
        bool fits = true;
        d = e;
        R = 2.0f * (n - 1.0f) * f;
        for (int i = 0; i < 40; i++)
        {
            float disc = Mathf.Max(f * f - f * d / n, 0.0f);
            R = (n - 1.0f) * (f + Mathf.Sqrt(disc));
            if (R < a * 1.001f) { R = a * 1.001f; fits = false; }
            else fits = true;
            float sag = R - Mathf.Sqrt(R * R - a * a);
            d = 2.0f * sag + e;
        }
        h = (n - 1.0f) * f * d / (n * R);
        return fits;
    }

    // 19_0: % of the lens opening a sensor point (x, z from the axis) sees through both faces of the pinhole floor,
    // relative to the sensor center. Straight lines from the sensor to the lens center plane, 64 x 64 grid over the lens.
    private float PinholeLightPct(Vector2 sensorPoint, float lensCenterHeight)
    {
        float rLens = Mathf.Max(lensDiameterMM, 0.001f) * 0.5f;
        float rHole = Mathf.Max(pinholeDiameterMM, 0.001f) * 0.5f;
        // 23_0: the straight part of the ray runs from the lens to the glass bottom; it bends there toward the die.
        float span = Mathf.Max(glassBottomHeightMM - lensCenterHeight, 1e-4f);  // lens center plane to glass bottom
        float k0 = (floorUndersideHeightMM - lensCenterHeight) / span;          // where each floor face sits along the air part (0 = lens, 1 = glass bottom)
        float k1 = (floorTopHeightMM - lensCenterHeight) / span;
        float tG = Mathf.Max(chipGlassToWaferMM, 0.0f), nG = Mathf.Max(chipGlassIndex, 1.0f);
        const int N = 64;
        int passed = 0, passedCenter = 0;
        for (int i = 0; i < N; i++)
            for (int j = 0; j < N; j++)
            {
                Vector2 u = new Vector2(((i + 0.5f) / N * 2.0f - 1.0f) * rLens, ((j + 0.5f) / N * 2.0f - 1.0f) * rLens);
                if (u.sqrMagnitude > rLens * rLens) continue;
                Vector2 g = GlassBendPoint(u, sensorPoint, span, tG, nG);
                Vector2 g0 = GlassBendPoint(u, Vector2.zero, span, tG, nG);
                if (ThroughHole(u, g, k0, rHole) && ThroughHole(u, g, k1, rHole)) passed++;
                if (ThroughHole(u, g0, k0, rHole) && ThroughHole(u, g0, k1, rHole)) passedCenter++;
            }
        return passedCenter == 0 ? 0.0f : 100.0f * passed / passedCenter;
    }

    // 23_0: where the ray from lens point u to die point s crosses the glass bottom (Snell: sin(air) = n sin(glass)).
    // hAir = lens plane to glass bottom, tGlass = glass thickness. Solved by halving the interval.
    private static Vector2 GlassBendPoint(Vector2 u, Vector2 s, float hAir, float tGlass, float n)
    {
        Vector2 d = s - u;
        float D = d.magnitude;
        if (D < 1e-7f || tGlass <= 0.0f) return s;
        float lo = 0.0f, hi = D;                       // x = horizontal distance covered in the air
        for (int it = 0; it < 40; it++)
        {
            float x = 0.5f * (lo + hi);
            float sinAir = x / Mathf.Sqrt(x * x + hAir * hAir);
            float y = D - x;
            float sinGlass = y / Mathf.Sqrt(y * y + tGlass * tGlass);
            if (sinAir < n * sinGlass) lo = x; else hi = x;
        }
        return u + d * (0.5f * (lo + hi) / D);
    }

    private static bool ThroughHole(Vector2 lensPoint, Vector2 sensorPoint, float k, float rHole)
    {
        if (k <= 0.0f || k >= 1.0f) return true;            // that face is not between the lens and the sensor
        Vector2 p = lensPoint + (sensorPoint - lensPoint) * k;
        return p.sqrMagnitude <= rHole * rHole;
    }

    // 11_0: 1:1 lens. One input, a = surface to lens center = lens center to sensor.
    // Symmetric lens: each principal plane sits delta/2 from the lens center (delta = d - 2h).
    // So the distance to each principal plane is a - delta/2, and 1:1 needs f = (a - delta/2) / 2.
    // delta depends on the lens shape, so repeat until the values settle.
    private void UpdateLensDesign()
    {
        if (lensFromDatasheet)   // 42_0: HDNS-2100 values; 2a + glass focus shift = object to image distance
        {
            float tG42 = Mathf.Max(chipGlassToWaferMM, 0.0f), nG42 = Mathf.Max(chipGlassIndex, 1.0f);
            float shift42 = refocusForGlass ? tG42 - tG42 / nG42 : 0.0f;
            surfaceToLensMM = Mathf.Max((lensObjectToImageMM - shift42) * 0.5f, 0.1f);
            lensDiameterMM = Mathf.Max(2.0f * surfaceToLensMM * Mathf.Tan(Mathf.Asin(Mathf.Clamp(lensNumericalAperture, 0.01f, 0.9f))), 0.01f);
            refractiveIndex = Mathf.Clamp(lensIndexDatasheet, 1.2f, 2.0f);
        }
        float a = Mathf.Max(surfaceToLensMM, 0.1f);
        float halfAperture = Mathf.Max(lensDiameterMM, 0.001f) * 0.5f;
        float R = 1.0f, d = 0.0f, h = 0.0f, delta = 0.0f;
        bool fits = true;

        float f = a * 0.5f;
        for (int it = 0; it < 30; it++)
        {
            fits = SolveLens(f, halfAperture, out R, out d, out h);
            delta = d - 2.0f * h;
            f = Mathf.Max((a - delta * 0.5f) * 0.5f, 0.001f);
        }
        fits = SolveLens(f, halfAperture, out R, out d, out h);
        delta = d - 2.0f * h;

        _so = 2.0f * f;   // 1/f = 1/so + 1/si with so = si gives so = si = 2f
        _si = 2.0f * f;
        _lensD = d; _lensH = h; _lensDelta = delta;

        // 23_0 chip glass: t of glass acts like t / n of air, so the sharp image lands (t - t/n) deeper.
        float tGlass = Mathf.Max(chipGlassToWaferMM, 0.0f);
        float nGlass = Mathf.Max(chipGlassIndex, 1.0f);
        glassFeltThicknessMM = tGlass / nGlass;
        focusShiftMM = tGlass - glassFeltThicknessMM;
        _glassShift = refocusForGlass ? focusShiftMM : 0.0f;
        float rg = (nGlass - 1.0f) / (nGlass + 1.0f);
        glassTransmissionPct = (1.0f - rg * rg) * 100.0f;
        pixelSizeMM = Mathf.Max(sensorSize.x, 0.001f) / 30.0f;

        focalLengthMM = f;
        curvatureRadiusMM = R;
        centerThicknessMM = d;
        principalPlaneOffsetMM = h;
        lensCenterToSensorMM = _si + delta * 0.5f + _glassShift;   // 23_0: + focus shift
        gapMM = a - d * 0.5f;
        sensorToSurfaceMM = _so + delta + _si + _glassShift;          // 23_0: + focus shift
        dieHeightMM = sensorToSurfaceMM;
        glassBottomHeightMM = sensorToSurfaceMM - tGlass;
        surfaceToChipTopMM = sensorToSurfaceMM + Mathf.Max(chipHeightMM - chipGlassToWaferMM, 0.0f);
        underHeightLimit = surfaceToChipTopMM <= heightLimitMM;
        magnificationResult = _si / _so;
        fNumber = f / Mathf.Max(lensDiameterMM, 0.001f);
        fieldOfViewMM = new Vector2(sensorSize.x, sensorSize.y) / Mathf.Max(magnificationResult, 1e-4f);

        // 12_0 housing: the floor (pinhole plate) sits on the lens top, the walls reach the chip top.
        float wall = Mathf.Max(housingWallMM, 0.01f);
        float gapToWall = Mathf.Max(chipToWallGapMM, 0.0f);
        pinholeDiameterMM = Mathf.Max(lensDiameterMM, 0.001f);
        floorAboveLensCenterMM = d * 0.5f;
        floorUndersideHeightMM = a + floorAboveLensCenterMM;
        floorTopHeightMM = floorUndersideHeightMM + Mathf.Max(housingFloorMM, 0.005f);
        housingHeightMM = Mathf.Max(surfaceToChipTopMM - floorUndersideHeightMM, 0.01f);
        housingOutsideSizeMM = new Vector2(Mathf.Max(chipBodyWidthMM, 0.1f) + 2.0f * (gapToWall + wall),
                                           Mathf.Max(chipBodyDepthMM, 0.1f) + 2.0f * (gapToWall + wall));
        floorToChipAirMM = (sensorToSurfaceMM - Mathf.Max(chipGlassToWaferMM, 0.0f)) - floorTopHeightMM;

        // 17_0 lens holder plate: from the bottom of the lens edge up to the floor underside, filling the walls' inside.
        holderSizeMM = new Vector2(Mathf.Max(chipBodyWidthMM, 0.1f) + 2.0f * gapToWall,
                                   Mathf.Max(chipBodyDepthMM, 0.1f) + 2.0f * gapToWall);
        holderBottomHeightMM = a - Mathf.Max(lensEdgeThicknessMM, 0.005f) * 0.5f;
        holderTopHeightMM = floorUndersideHeightMM;
        holderThicknessMM = holderTopHeightMM - holderBottomHeightMM;

        // 19_0 vignetting: share of the lens opening each sensor point still sees through the pinhole
        float halfX = Mathf.Max(sensorSize.x, 0.001f) * 0.5f, halfZ = Mathf.Max(sensorSize.y, 0.001f) * 0.5f;
        // 26_0: this check costs about a million small steps (glass bend search for 3 x 64 x 64 lens points), and
        // UpdateLensDesign runs every frame. Since 23_0 that dropped the frame rate. Now it runs only when an input changes.
        Vector4 vigKeyA = new Vector4(a, lensDiameterMM, pinholeDiameterMM, sensorToSurfaceMM);
        Vector4 vigKeyB = new Vector4(floorUndersideHeightMM, floorTopHeightMM, glassBottomHeightMM, chipGlassIndex);
        Vector4 vigKeyC = new Vector4(halfX, halfZ, chipGlassToWaferMM, 0.0f);
        if (vigKeyA != _vigKeyA || vigKeyB != _vigKeyB || vigKeyC != _vigKeyC)
        {
            _vigKeyA = vigKeyA; _vigKeyB = vigKeyB; _vigKeyC = vigKeyC;
            lightAtHalfwayPct = PinholeLightPct(new Vector2(halfX * 0.5f, 0.0f), a);
            lightAtEdgePct = PinholeLightPct(new Vector2(halfX, 0.0f), a);
            lightAtCornerPct = PinholeLightPct(new Vector2(halfX, halfZ), a);
        }

        // 24_0 natural falloff (cos^4) from the lens center to the die as the light feels it
        float hFeel = Mathf.Max(_si + delta * 0.5f, 1e-4f);
        float cEdge = hFeel * hFeel / (hFeel * hFeel + halfX * halfX);
        float cCorner = hFeel * hFeel / (hFeel * hFeel + halfX * halfX + halfZ * halfZ);
        naturalFalloffEdgePct = cEdge * cEdge * 100.0f;
        naturalFalloffCornerPct = cCorner * cCorner * 100.0f;

        if (!fits) lensStatus = "Lens Diameter too large for this distance: reduce Lens Diameter or increase a.";
        else if (gapMM <= 0.0f) lensStatus = "The lens touches the surface: increase a.";
        else if (!underHeightLimit) lensStatus = "Sharp 1:1, but over the height limit: reduce a.";
        else if (floorToChipAirMM < 0.0f) lensStatus = "The pinhole floor reaches into the chip: increase a or reduce Housing Floor.";
        else lensStatus = "OK - sharp 1:1 image, under the height limit.";
    }

    // 46_0: LED on the light pipe face, light from the pipe exit (the lens geometry is the one in UpdateLensA45).
    // Calibration: 45_0 used 3.0 mW/sr at 20 mA with the LED 3.86 mm from the spot (1.0 mm high, 15 degrees). The shader
    // scale K keeps that value when the LED output equals 45_0's, so the picture keeps the same scale.
    private const float LED_REF_MWSR_46 = 3.0f;
    private const float LED_CAL_DIST_MM_46 = 3.8637f;

    // LED output on the way to the exit (mW/sr): datasheet intensity x drive current / test current x pipe share.
    private float LedIntensityEff46()
    {
        return Mathf.Max(ledRadiantIntensityMWsr, 0.0f)
             * (Mathf.Max(ledDriveCurrentMA, 0.0f) / Mathf.Max(ledTestCurrentMA, 0.01f))
             * Mathf.Clamp01(ledPipeTransmission);
    }

    // K for the shaders: irradiance = K x cos x beam / d^2 (d in Unity units), so K = (45_0 distance)^2 x I / I_45.
    private float LedScaleK46()
    {
        float d = LED_CAL_DIST_MM_46 * MmToUnit;
        return d * d * LedIntensityEff46() / LED_REF_MWSR_46;
    }

    private void UpdateLedDesign()
    {
        float sg = lensPartPipeTowardPlusZ ? 1.0f : -1.0f;

        // light pipe, same numbers as UpdateLensA45 (mm above the paper spot)
        float yR = lensReferencePlaneMM;
        float yT = yR + Mathf.Max(lensPartHousingHeightMM, 0.1f);
        float pipeTop = yR + Mathf.Max(lensPartPipeTopMM, lensPartHousingHeightMM);
        float hu = Mathf.Max(lensPartTopLengthMM, 0.1f) * 0.5f;
        float reach = Mathf.Max(lensPartPipeReachMM, hu + 0.5f);
        float foot = reach + (pipeTop - yR) * 0.33f;   // the LED face leans out to the reference plane
        Vector2 faceMid = new Vector2((reach + foot) * 0.5f, (pipeTop + yR) * 0.5f);   // (distance out, height)
        Vector2 faceEdge = new Vector2(foot - reach, yR - pipeTop);
        Vector2 faceOut = new Vector2(-faceEdge.y, faceEdge.x).normalized;             // outward, as in UpdateLensA45

        // LED body: window at the middle of the pipe's LED face, aimed into the pipe; the body stands outside it
        _ledBodyWinRel = new Vector3(0.0f, faceMid.y, sg * faceMid.x);
        _ledBodyAim = new Vector3(0.0f, -faceOut.y, -sg * faceOut.x).normalized;
        _ledAxisL = Vector3.right;                                                      // body length lies sideways
        _ledBodyAxisW = Vector3.Cross(_ledBodyAim, _ledAxisL).normalized;

        // light: the middle of the exit's inner face, aimed at the paper spot
        float exitOuter = Mathf.Max(lensPartExitOuterMM, 0.1f);
        float exitInner = Mathf.Max(exitOuter - Mathf.Max(lensPartExitLengthMM, 0.05f), 0.0f);
        float exitBottom = yR - Mathf.Max(lensPartExitBelowMM, 0.0f);
        float h = 0.5f * (exitBottom + yT);            // light height above the paper
        float D = exitInner;                            // light distance along Z from the spot
        _ledLightRel = new Vector3(0.0f, h, sg * D);
        _ledAim = (-_ledLightRel).normalized;           // toward the paper spot
        ledDistanceFromAxisMM = D;
        float dLight = _ledLightRel.magnitude;
        ledToSpotMM = dLight;

        // LED body corners (the box of ledBodySizeMM on the pipe face)
        Vector3 size = new Vector3(Mathf.Max(ledBodySizeMM.x, 0.01f), Mathf.Max(ledBodySizeMM.y, 0.01f), Mathf.Max(ledBodySizeMM.z, 0.01f));
        float minY = float.MaxValue, maxY = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue, maxX = 0.0f;
        for (int i = 0; i < 8; i++)
        {
            float sl = ((i & 1) == 0 ? -0.5f : 0.5f) * size.x;
            float sw = ((i & 2) == 0 ? -0.5f : 0.5f) * size.y;
            float depth = (i & 4) == 0 ? 0.0f : -size.z;
            Vector3 p = _ledBodyWinRel + _ledAxisL * sl + _ledBodyAxisW * sw + _ledBodyAim * depth;
            minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
            minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            maxX = Mathf.Max(maxX, Mathf.Abs(p.x));
        }
        ledLowestPointMM = minY;
        ledHighestPointMM = maxY;
        ledNearestZMM = minZ;
        ledFarthestZMM = maxZ;

        // light angles at the patch edges (the patch the sensor sees, along Z)
        float fx = fieldOfViewMM.x * 0.5f, fz = fieldOfViewMM.y * 0.5f;
        angleAtNearEdgeDeg = Mathf.Atan2(h, D - fz) * Mathf.Rad2Deg;
        angleAtFarEdgeDeg = Mathf.Atan2(h, D + fz) * Mathf.Rad2Deg;

        // beam pattern: cos^m, half strength at half the beam angle (the exit keeps the LED pattern: no pipe-output data)
        float halfBeam = Mathf.Clamp(ledBeamAngleDeg, 10.0f, 170.0f) * 0.5f * Mathf.Deg2Rad;
        beamPower = Mathf.Log(0.5f) / Mathf.Log(Mathf.Cos(halfBeam));
        float minBeam = 1.0f;
        for (int i = 0; i < 4; i++)
        {
            Vector3 corner = new Vector3((i & 1) == 0 ? -fx : fx, 0.0f, (i & 2) == 0 ? -fz : fz);
            float c = Mathf.Max(Vector3.Dot((corner - _ledLightRel).normalized, _ledAim), 0.0f);
            minBeam = Mathf.Min(minBeam, Mathf.Pow(c, beamPower));
        }
        beamAtPatchCornersPct = minBeam * 100.0f;

        // light shield = the housing wall on the LED side, from its inner face to its outer face
        float wall = Mathf.Max(housingWallMM, 0.01f);
        float zOuter = housingOutsideSizeMM.y * 0.5f - sensorOffsetMM.y;   // 23_0: the housing follows the chip, off the axis
        float zInner = zOuter - wall;
        usefulLightAtShieldMM = float.MinValue;
        foreach (float zp in new float[] { -fz, fz })             // light -> patch edges (the highest rays)
            foreach (float zw in new float[] { zInner, zOuter })
                usefulLightAtShieldMM = Mathf.Max(usefulLightAtShieldMM, h * (zw - zp) / Mathf.Max(D - zp, 1e-4f));
        fogLightAtShieldMM = float.MaxValue;                      // light -> lowest point of the lens
        foreach (float zw in new float[] { zInner, zOuter })
            fogLightAtShieldMM = Mathf.Min(fogLightAtShieldMM, gapMM + (h - gapMM) * zw / Mathf.Max(D, 1e-4f));
        float shield = Mathf.Max(shieldBottomHeightMM, 0.0f);
        bool hasSkirt = shield < floorUndersideHeightMM;
        shieldPassesUsefulLight = usefulLightAtShieldMM < shield;
        shieldBlocksFogLight = hasSkirt && fogLightAtShieldMM >= shield;

        // whole mouse fit (mouse centered on the sensor axis)
        float halfLimX = mouseSizeLimitMM.x * 0.5f, halfLimZ = mouseSizeLimitMM.y * 0.5f;
        mouseHighestPointMM = Mathf.Max(ledHighestPointMM, surfaceToChipTopMM);
        bool ledInside = maxX <= halfLimX && maxZ <= halfLimZ;
        bool housingInside = housingOutsideSizeMM.x * 0.5f + Mathf.Abs(sensorOffsetMM.x) <= halfLimX
                          && housingOutsideSizeMM.y * 0.5f + Mathf.Abs(sensorOffsetMM.y) <= halfLimZ;   // 23_0
        fitsInMouse = ledInside && housingInside && mouseHighestPointMM <= mouseHeightLimitMM && ledLowestPointMM > 0.0f;

        if (ledLowestPointMM <= surfaceHeightMaxMM) ledStatus = "The LED body touches the paper: check the light pipe height.";
        else if (ledNearestZMM <= zOuter) ledStatus = "The LED body runs into the housing: check the light pipe reach.";
        else if (ledHighestPointMM > mouseHeightLimitMM) ledStatus = "The LED is over the mouse height limit: the lens light pipe is taller than the limit.";
        else if (!ledInside) ledStatus = "The LED is outside the mouse size limit: the lens light pipe reaches further than the limit.";
        else if (!fitsInMouse) ledStatus = "The chip or housing does not fit the mouse size limit.";
        else if (!shieldPassesUsefulLight) ledStatus = "The shield blocks the useful light: raise Shield Bottom Height.";
        else if (!shieldBlocksFogLight) ledStatus = "The shield does not block the direct LED-to-lens light: lower Shield Bottom Height.";
        else ledStatus = "OK - the LED sits on the pipe face, its light leaves at the exit, and the shield passes it.";

        // physical LED irradiance at the paper spot: 1000 x mW/sr x cos / d^2 (W/m2, distances in mm); 45_0 for comparison
        float cosSpot = h / Mathf.Max(dLight, 1e-4f);
        ledSpotIrradianceWm2 = 1000.0f * LedIntensityEff46() * cosSpot / Mathf.Max(dLight * dLight, 1e-6f);
        float cos45 = 1.0f / LED_CAL_DIST_MM_46;   // 45_0: 1.0 mm high
        float e45 = 1000.0f * LED_REF_MWSR_46 * cos45 / (LED_CAL_DIST_MM_46 * LED_CAL_DIST_MM_46);
        ledVsPlacement45 = ledSpotIrradianceWm2 / Mathf.Max(e45, 1e-6f);
    }

    // 39_0: every uniform goes to all five compute files, in the same order 38_0 set it on its one file, so each
    // kernel sees the same values when it runs. A file ignores the names it does not declare.
    private readonly ComputeShader[] _shaders39 = new ComputeShader[5];
    private bool _missingShaderLogged39;
    private void SetFloatAll(string name, float v) { foreach (var c in _shaders39) c.SetFloat(name, v); }
    private void SetIntAll(string name, int v) { foreach (var c in _shaders39) c.SetInt(name, v); }
    private void SetIntsAll(string name, params int[] v) { foreach (var c in _shaders39) c.SetInts(name, v); }
    private void SetVectorAll(string name, Vector4 v) { foreach (var c in _shaders39) c.SetVector(name, v); }
    private void SetVectorArrayAll(string name, Vector4[] v) { foreach (var c in _shaders39) c.SetVectorArray(name, v); }
    private void SetMatrixAll(string name, Matrix4x4 v) { foreach (var c in _shaders39) c.SetMatrix(name, v); }

    private void OnRenderImage(RenderTexture source, RenderTexture destination)
    {
        // 39_0: all five compute files must be assigned (Dependencies)
        if (traceShader == null || sensorShader == null || postShader == null || focusShader == null || denoiseShader == null)
        {
            if (!_missingShaderLogged39) Debug.LogError("Main_SimulationSensor_46_0: assign the five Compu_SimulationSensor_46_0_*.compute files under Dependencies.", this);
            _missingShaderLogged39 = true;
            Graphics.Blit(source, destination);
            return;
        }
        _missingShaderLogged39 = false;
        _shaders39[0] = traceShader; _shaders39[1] = sensorShader; _shaders39[2] = postShader;
        _shaders39[3] = focusShader; _shaders39[4] = denoiseShader;
        int width = source.width;
        int height = source.height;

        EnsureBuffersCreated(width, height);
        EnsureSensorImage();
        UpdateLensDesign();
        EnsureSurface();
        UpdateLedDesign();   // after EnsureSurface: the touch check uses the surface's highest point
        EnsureMarks();       // 20_0

        Vector2 mousePos = ComputeMousePosition(Time.time);
        bool mouseMoved = !_hasLastMousePos || (mousePos - _lastMousePos).sqrMagnitude > 1e-12f;
        _lastMousePos = mousePos;
        _hasLastMousePos = true;

        if (mouseMoved)
        {
            _currentSample = 0;
            _sensorSample = 0;
        }

        bool camMoved = transform.hasChanged;   // 35_0
        if (transform.hasChanged)
        {
            _currentSample = 0;
            transform.hasChanged = false;
        }

        // 36_0: movable light - keys, orbit or object. Any change restarts the picture (and counts as moving).
        UpdateMovableLightKeys();
        _moveLightMM = ComputeMovableLightMM();
        _moveLightAim = ComputeMovableLightAim(_moveLightMM);   // 37_0
        _onlyMovableLight = spotlightOnly && movableLight != MovableLightMode.Off && movableLightIntensity > 0.0f;
        bool lightMoved = (_moveLightMM - _lastMoveLightMM).sqrMagnitude > 1e-10f || movableLight != _lastLightMode
                          || (_moveLightAim - _lastMoveLightAim).sqrMagnitude > 1e-10f || lightType != _lastLightType;
        _lastMoveLightMM = _moveLightMM;
        _lastLightMode = movableLight;
        _lastMoveLightAim = _moveLightAim;
        _lastLightType = lightType;
        if (lightMoved) _currentSample = 0;

        // 35_0: fast preview while anything moves, full quality once everything has been still for Still Delay
        if (mouseMoved || camMoved || lightMoved) _lastMoveTime = Time.unscaledTime;
        bool previewNow = fastPreviewWhileMoving && (Time.unscaledTime - _lastMoveTime) < Mathf.Max(stillDelaySec, 0.0f);
        if (_previewNow && !previewNow) _currentSample = 0;   // back to full quality: start the clean picture fresh
        _previewNow = previewNow;
        if (Input.GetKeyDown(screenshotKey)) RequestScreenshot();

        _currentSample++;
        _sensorSample++;

        float surfaceRefY = patchCenter.y;   // the surface's mean height is patchCenter.y
        float sensorY = surfaceRefY + sensorToSurfaceMM;   // 11_0: = surface + 2a
        float opticalSensorY = sensorY - _glassShift;        // 23_0: where the die would be without the glass
        float lensY = opticalSensorY - _si - _lensD * 0.5f + _lensH;
        float focusPlaneY = opticalSensorY - _si - _lensDelta - _so;   // lands on the surface at 1:1
        float rearPlaneY = opticalSensorY - _si;                    // lens point on the sensor side
        float frontPlaneY = opticalSensorY - _si - _lensDelta;      // lens point on the surface side
        float sensorToLensCenter = opticalSensorY - lensY;
        float lensCenterToFocus = lensY - focusPlaneY;

        // 12_0 housing: floor underside on the lens top, size around the chip, height up to the chip top.
        float housingBottomY = lensY + floorAboveLensCenterMM;
        float housingHalfW = housingOutsideSizeMM.x * 0.5f;
        float housingHalfD = housingOutsideSizeMM.y * 0.5f;
        float housingWall = Mathf.Min(Mathf.Max(housingWallMM, 0.01f), Mathf.Min(housingHalfW, housingHalfD) * 0.9f);

        int kernelMain = traceShader.FindKernel("CSMain");
        int nSub = (int)subSamplesPerSide;                                      // 22_0
        int kernelSensor = sensorShader.FindKernel("CSSensor" + nSub);

        // --- Uniform Bindings ---
        SetFloatAll("_Time", Time.time);
        SetIntAll("_SampleIndex", _currentSample);
        // 46_0 LED: the light at the pipe exit and the body on the pipe face, both moving with the mouse
        Vector3 spotMM = new Vector3(mousePos.x, surfaceRefY, mousePos.y);   // paper spot under the lens
        Vector3 lightPosition = spotMM + _ledLightRel;   // 46_0: the light at the pipe exit
        Vector3 bodyWinMM = spotMM + _ledBodyWinRel;     // 46_0: the LED window on the pipe face
        Vector3 ledSize = new Vector3(Mathf.Max(ledBodySizeMM.x, 0.01f), Mathf.Max(ledBodySizeMM.y, 0.01f), Mathf.Max(ledBodySizeMM.z, 0.01f));
        SetVectorAll("_LightPosition", new Vector4(lightPosition.x * MmToUnit, lightPosition.y * MmToUnit, lightPosition.z * MmToUnit, 1.0f));
        SetFloatAll("_LightIntensity", lightIntensity);
        SetVectorAll("_LedAim", _ledAim);
        SetVectorAll("_LedAxisL", _ledAxisL);
        SetVectorAll("_LedBodyWin", new Vector4(bodyWinMM.x * MmToUnit, bodyWinMM.y * MmToUnit, bodyWinMM.z * MmToUnit, 1.0f));
        SetVectorAll("_LedBodyAim", _ledBodyAim);
        SetVectorAll("_LedBodyAxisW", _ledBodyAxisW);
        SetVectorAll("_LedHalf", new Vector4(ledSize.x * 0.5f, ledSize.z * 0.5f, ledSize.y * 0.5f, 0.0f) * MmToUnit);   // x = length, y = along the aim, z = width
        SetFloatAll("_LedBase", Mathf.Min(Mathf.Max(ledBaseMM, 0.0f), ledSize.z) * MmToUnit);
        SetFloatAll("_LedWindowRadius", Mathf.Max(ledWindowRadiusMM, 0.01f) * MmToUnit);
        SetFloatAll("_LedBeamPower", Mathf.Max(beamPower, 0.01f));
        SetFloatAll("_IntensityClamp", intensityClamp);

        int cellsX = Mathf.Clamp(gridCells.x, 1, 256);
        int cellsY = Mathf.Clamp(gridCells.y, 1, 256);
        SetVectorAll("_SensorCenter", new Vector4(mousePos.x * MmToUnit, sensorY * MmToUnit, mousePos.y * MmToUnit, 0.0f));
        SetVectorAll("_SensorHalfSize", new Vector4(Mathf.Max(sensorSize.x, 0.001f) * 0.5f * MmToUnit, Mathf.Max(sensorSize.y, 0.001f) * 0.5f * MmToUnit, 0, 0));
        SetVectorAll("_SensorGridCells", new Vector4(cellsX, cellsY, 0, 0));
        SetFloatAll("_SensorLineWidth", gridLineWidth);
        SetFloatAll("_SensorBorderWidth", borderWidth);
        SetVectorAll("_SensorColor", ColorToVector(sensorColor));
        SetVectorAll("_SensorGridColor", ColorToVector(gridLineColor));
        SetVectorAll("_SensorBorderColor", ColorToVector(borderColor));

        // 23_0: the chip (and the housing and holder around it) sits off the lens axis; the pinhole stays on the axis
        Vector2 chipXZ = mousePos - sensorOffsetMM;
        SetVectorAll("_PinholeXZ", new Vector4(mousePos.x * MmToUnit, mousePos.y * MmToUnit, 0.0f, 0.0f));
        SetVectorAll("_HousingCenter", new Vector4(chipXZ.x * MmToUnit, housingBottomY * MmToUnit, chipXZ.y * MmToUnit, 0.0f));
        SetVectorAll("_HousingSize", new Vector4(housingHalfW * MmToUnit, Mathf.Max(housingHeightMM, 0.1f) * MmToUnit, housingHalfD * MmToUnit, 0.0f));
        SetFloatAll("_HousingWall", housingWall * MmToUnit);
        SetFloatAll("_HousingFloor", Mathf.Max(housingFloorMM, 0.005f) * MmToUnit);   // 12_0
        SetFloatAll("_PinholeRadius", Mathf.Max(pinholeDiameterMM, 0.01f) * 0.5f * MmToUnit);
        // 16_0 light shield: the walls reach down to this height (never higher than the floor underside)
        SetFloatAll("_HousingWallBottom", Mathf.Min(surfaceRefY + Mathf.Max(shieldBottomHeightMM, 0.0f), housingBottomY) * MmToUnit);
        // 17_0 lens holder plate: inside of the walls, from the lens edge bottom up to the floor underside
        float holderBottomY = lensY - Mathf.Max(lensEdgeThicknessMM, 0.005f) * 0.5f;
        float holderHalfH = Mathf.Max(housingBottomY - holderBottomY, 0.0f) * 0.5f;
        SetVectorAll("_HolderCenter", new Vector4(chipXZ.x * MmToUnit, (holderBottomY + holderHalfH) * MmToUnit, chipXZ.y * MmToUnit, 0.0f));
        // 23_0 chip glass: chip body footprint, from the glass bottom up to the die
        float tGl = Mathf.Max(chipGlassToWaferMM, 0.0f);
        float glassBottomY = sensorY - tGl;
        SetFloatAll("_GlassBottomY", glassBottomY * MmToUnit);
        SetFloatAll("_GlassIndex", Mathf.Max(chipGlassIndex, 1.0f));
        SetFloatAll("_GlassShift", focusShiftMM * MmToUnit);
        SetVectorAll("_ChipGlassCenter", new Vector4(chipXZ.x * MmToUnit, (glassBottomY + tGl * 0.5f) * MmToUnit, chipXZ.y * MmToUnit, 0.0f));
        // 25_0 silicon die (main view): chip footprint, from just above the die face up to the chip top
        float dieTopY = sensorY + Mathf.Max(chipHeightMM - chipGlassToWaferMM, 0.01f);
        float dieBottomY = sensorY + 0.002f;   // 29_0: drawing only - 2 x the hit tolerance above the sensor, so the die box never
                                               // ties with the sensor (flicker). The glass top still lands on the die (28_0).
        SetVectorAll("_ChipDieCenter", new Vector4(chipXZ.x * MmToUnit, (dieBottomY + dieTopY) * 0.5f * MmToUnit, chipXZ.y * MmToUnit, 0.0f));
        SetVectorAll("_ChipDieHalf", new Vector4(Mathf.Max(chipBodyWidthMM, 0.1f) * 0.5f * MmToUnit, (dieTopY - dieBottomY) * 0.5f * MmToUnit, Mathf.Max(chipBodyDepthMM, 0.1f) * 0.5f * MmToUnit, 0.0f));
        SetVectorAll("_ChipGlassHalf", new Vector4(Mathf.Max(chipBodyWidthMM, 0.1f) * 0.5f * MmToUnit, Mathf.Max(tGl * 0.5f, 0.0f) * MmToUnit, Mathf.Max(chipBodyDepthMM, 0.1f) * 0.5f * MmToUnit, 0.0f));
        SetVectorAll("_HolderHalfSize", new Vector4(Mathf.Max(housingHalfW - housingWall, 0.0f) * MmToUnit, holderHalfH * MmToUnit, Mathf.Max(housingHalfD - housingWall, 0.0f) * MmToUnit, 0.0f));

        SetVectorAll("_RayApexTop", new Vector4(mousePos.x * MmToUnit, rearPlaneY * MmToUnit, mousePos.y * MmToUnit, 0.0f));
        SetVectorAll("_RayApexBottom", new Vector4(mousePos.x * MmToUnit, frontPlaneY * MmToUnit, mousePos.y * MmToUnit, 0.0f));
        SetFloatAll("_FocusPlaneY", focusPlaneY * MmToUnit);
        SetFloatAll("_SurfaceRatio", _so / Mathf.Max(_si, 1e-4f));
        SetFloatAll("_VectorRadius", vectorThicknessMM * MmToUnit);

        SetFloatAll("_LensY", lensY * MmToUnit);
        SetFloatAll("_LensRadius", Mathf.Max(lensDiameterMM, 0.001f) * 0.5f * MmToUnit);
        SetFloatAll("_SensorImageDist", sensorToLensCenter * MmToUnit);
        SetFloatAll("_ObjectDist", lensCenterToFocus * MmToUnit);
        SetFloatAll("_LensCurvRadius", curvatureRadiusMM * MmToUnit);
        SetFloatAll("_LensThickness", centerThicknessMM * MmToUnit);
        SetFloatAll("_LensEdge", Mathf.Max(lensEdgeThicknessMM, 0.005f) * MmToUnit);
        SetFloatAll("_LensIndex", Mathf.Max(refractiveIndex, 1.01f));
        SetFloatAll("_UseRealLens", useRealLens ? 1.0f : 0.0f);
        SetFloatAll("_SensorOpacity", sensorOpacity);
        SetFloatAll("_SensorBlend", 1.0f / _sensorSample);
        SetFloatAll("_SensorExposure", sensorExposure);
        // 24_0 stray light
        SetFloatAll("_HousingReflectance", housingIrReflectance);
        SetIntAll("_StrayBounces", Mathf.Clamp(strayBounces, 0, 2));
        // 25_0 speed
        SetIntAll("_MainBounces", Mathf.Clamp(mainViewBounces, 1, 8));
        bool strayNow = _sensorSample <= 1 || (Time.frameCount % Mathf.Max(strayEveryNFrames, 1)) == 0;   // always on the first frame after a reset
        SetFloatAll("_StrayThisFrame", strayNow ? 1.0f : 0.0f);
        SetFloatAll("_LensGhosts", lensGhosts ? 1.0f : 0.0f);
        SetFloatAll("_NaturalFalloff", naturalFalloff ? 1.0f : 0.0f);
        SetIntAll("_SensorView", (int)sensorView);
        // 27_0: main view objects, one bit each (drawing only)
        bool[] show = { showSurface, showMarks, showGroundPlane, showLedBody, showLedGlow, showLens, showLensHolder,
                        showHousingFloor, showHousingWalls, showChipGlass, showSiliconDie, showSensorPlane, showSensorImage,
                        showSensorGrid, showArrowsUp, showArrowsDown, showAxes,
                        showCasePins, showCaseTop, realCaseLook,     // 31_0: bits 17, 18, 19
                        realLedLook };                               // 32_0: bit 20
        int mask = 0;
        for (int i = 0; i < show.Length; i++) if (show[i]) mask |= 1 << i;
        SetIntAll("_ShowMask", mask);
        // 31_0: sensor case look (drawing only)
        float caseTopY = housingBottomY + Mathf.Max(housingHeightMM, 0.1f);
        float pinExitY = Mathf.Max(caseTopY - Mathf.Max(pinExitBelowTopMM, 0.0f), housingBottomY + Mathf.Max(housingFloorMM, 0.005f));
        float pinPitch = housingHalfD * 2.0f * 0.22f;
        SetVectorAll("_PinSize", new Vector4(Mathf.Min(Mathf.Max(pinWidthMM, 0.01f), pinPitch * 0.8f), Mathf.Max(pinThicknessMM, 0.005f), Mathf.Max(pinOutMM, 0.0f), Mathf.Max(pinRiseMM, 0.0f)) * MmToUnit);
        SetVectorAll("_PinPlace", new Vector4(pinExitY * MmToUnit, pinPitch * MmToUnit, caseTopY * MmToUnit, 0.0f));
        SetFloatAll("_CaseBevel", Mathf.Max(caseEdgeRoundMM, 0.0f) * MmToUnit);
        SetFloatAll("_LedDieGlow", Mathf.Max(ledDieGlow, 0.0f));   // 32_0
        // 30_0 stage 7: light spread inside the paper
        SetFloatAll("_SpreadDist", (useSpread ? Mathf.Max(spreadDistanceMM, 0.0f) : 0.0f) * MmToUnit);
        spreadInPixels = (useSpread ? spreadDistanceMM : 0.0f) / Mathf.Max(sensorSize.x / 30.0f, 1e-4f);
        SetFloatAll("_EnableLensVisuals", enableLensVisuals ? 1.0f : 0.0f); // Pass toggle to compute shader

        SetVectorAll("_PatchCenter", patchCenter * MmToUnit);
        SetFloatAll("_PatchHalfSize", Mathf.Max(patchSize, 0.001f) * 0.5f * MmToUnit);
        // surface (15_0: values come from the Surface file)
        float refDist2 = LedScaleK46();   // 46_0: LED scale, equals the 45_0 value at 3.0 mW/sr (see LedScaleK46)
        SetFloatAll("_PaperHeightMin", surfaceHeightMinMM * MmToUnit);
        SetFloatAll("_PaperHeightMax", surfaceHeightMaxMM * MmToUnit);
        SetFloatAll("_PaperTileSize", Surface_SimulationSensor_Base_1_0.TileMM * MmToUnit);
        SetFloatAll("_PaperTexel", Surface_SimulationSensor_Base_1_0.TexelMM * MmToUnit);
        SetFloatAll("_PaperReflectance", surfaceReflectance);
        SetFloatAll("_PaperRefDist2", Mathf.Max(refDist2, 1e-12f));
        sensorShader.SetTexture(kernelSensor, "_PaperHeight", _surfaceTex);
        traceShader.SetTexture(kernelMain, "_PaperHeight", _surfaceTex);
        // 20_0 surface marks: reflectance = lerp(surface, mark, coverage)
        sensorShader.SetTexture(kernelSensor, "_MarkMap", _markTex);
        traceShader.SetTexture(kernelMain, "_MarkMap", _markTex);
        SetFloatAll("_MarkReflectance", markReflectance);
        SetFloatAll("_MarksEnabled", marksActive ? 1.0f : 0.0f);   // 27_0: physics

        sensorShader.SetTexture(kernelSensor, "SensorImage", _sensorImage);
        // 22_0: one thread group per pixel, one thread per ray
        sensorShader.Dispatch(kernelSensor, _sensorImage.width, _sensorImage.height, 1);
        raysPerFrame = _sensorImage.width * _sensorImage.height * nSub * nSub + (strayBounces > 0 && strayNow ? _sensorImage.width * _sensorImage.height * Mathf.Max(nSub * nSub / 16, 1) : 0);   // 26_0: stray on 1 of 16 grid points

        // 24_0: read the sensor image back now and then to measure the stray light share (g = clean, b = stray)
        if (!_strayReadPending && Time.frameCount % 30 == 0)
        {
            _strayReadPending = true;
            AsyncGPUReadback.Request(_sensorImage, 0, TextureFormat.RGBAFloat, req =>
            {
                _strayReadPending = false;
                if (req.hasError) return;
                var px = req.GetData<Color>();
                double clean = 0.0, stray = 0.0;
                for (int i = 0; i < px.Length; i++) { clean += px[i].g; stray += px[i].b; }
                strayLightPct = clean + stray > 0.0 ? (float)(100.0 * stray / (clean + stray)) : 0.0f;
            });
        }

        // ---- 33_0 beauty renderer: pass 1 = path tracer into the accumulation buffer, pass 2 = tone curve into the picture ----
        int spp = _previewNow ? 1 : Mathf.Clamp(samplesPerFrame, 1, 16);                                  // 35_0
        int bounces = _previewNow ? Mathf.Min(previewBounces, pathBounces) : pathBounces;
        int stepP = _previewNow ? (int)previewResolution : 1;
        samplesAccumulated = _currentSample * spp;
        SetIntAll("_SamplesPerFrame", spp);
        SetIntAll("_PathBounces", Mathf.Clamp(bounces, 1, 12));
        SetIntAll("_PreviewStep", stepP);
        SetFloatAll("_PaperShadows", paperShadows ? 1.0f : 0.0f);
        SetFloatAll("_FireflyClamp", furnaceTest ? 1e9f : Mathf.Max(fireflyClamp, 0.1f));   // 40_0: no clamp in the furnace test
        SetFloatAll("_UseEnvMap", environmentMap != null ? 1.0f : 0.0f);
        SetFloatAll("_EnvIntensity", _onlyMovableLight ? 0.0f : Mathf.Max(environmentIntensity, 0.0f));   // 37_0: Spotlight Only
        SetFloatAll("_EnvRotation", environmentRotationDeg * Mathf.Deg2Rad);
        traceShader.SetTexture(kernelMain, "_EnvMap", environmentMap != null ? (Texture)environmentMap : Texture2D.blackTexture);
        // 40_0 step 6: environment table for importance sampling. Rebuilt when the environment changes and read back
        // without waiting; until it arrives, bounce rays alone find the environment (as in 39_0).
        SetFloatAll("_Furnace", furnaceTest ? 1.0f : 0.0f);
        bool envLit40 = furnaceTest || (!_onlyMovableLight && environmentIntensity > 0.0f);
        EnsureEnvTable40(envLit40);
        traceShader.SetBuffer(kernelMain, "_EnvMarg", _envMarg40);
        traceShader.SetBuffer(kernelMain, "_EnvCond", _envCond40);
        traceShader.SetBuffer(kernelMain, "_EnvPdf", _envPdf40);
        SetVectorAll("_EnvTable", new Vector4(EnvW40, EnvH40, environmentSampling && envLit40 && _envReady40 ? 1.0f : 0.0f, 0.0f));
        // 41_0: measured spectra and the camera response (spectral mode), the die films
        bool spec41 = spectralRendering && !furnaceTest;
        EnsureSpecTables41();
        traceShader.SetBuffer(kernelMain, "_SpecTables", _specTables41);
        bool camOn41 = spec41 && cameraResponse && _camCcmOk41;
        SetVectorAll("_SpecUse", new Vector4(spec41 && measuredPaper ? 1.0f : 0.0f, spec41 && measuredInk ? 1.0f : 0.0f,
                                             spec41 && measuredCase ? 1.0f : 0.0f, camOn41 ? 1.0f : 0.0f));
        SetMatrixAll("_CamCcm", _camCcm41);
        SetFloatAll("_CamSpectral", camOn41 ? 1.0f : 0.0f);
        SetVectorAll("_DieFilm", new Vector4(Mathf.Max(dieOxideNM, 0.0f), Mathf.Max(dieNitrideNM, 0.0f), Mathf.Clamp(dieFilmVariation, 0.0f, 0.5f), dieFilms ? 1.0f : 0.0f));
        EnsureFilmLut41();
        traceShader.SetTexture(kernelMain, "_FilmLut", _filmLut41);
        if (!spectralRendering && (measuredPaper || measuredInk || measuredCase || cameraResponse))
            cameraResponseResult = "Measured spectra and the camera response need Spectral Rendering on.";
        SetVectorAll("_BackdropColor", ColorToVector(backdropColor.linear));
        SetVectorAll("_FloorColor", ColorToVector(floorColor.linear));
        SetFloatAll("_BackgroundMode", (float)(int)background);
        SetFloatAll("_LedViewStrength", Mathf.Max(ledViewStrength, 0.0f));
        SetVectorAll("_Rough", new Vector4(caseRoughness, goldRoughness, dieRoughness, epoxyRoughness));
        // 38_0: energy-correct reflection table and spectral conversion
        EnsurePhysicalLight38();
        SetFloatAll("_EnergyComp", energyCompensation ? 1.0f : 0.0f);
        traceShader.SetBuffer(kernelMain, "_GgxLut", _ggxLut38);
        SetFloatAll("_Spectral", spectralRendering ? 1.0f : 0.0f);
        SetMatrixAll("_RgbToCoef", _rgbToCoef38);
        SetVectorAll("_WhiteShape", _whiteShape38);
        SetFloatAll("_DispersionB", Mathf.Max(glassDispersionB, 0.0f));
        // 38_0 steps 3-5: chip housing, LED and paper physics
        SetFloatAll("_PixelAngle", 2.0f * Mathf.Tan(0.5f * _camera.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(height, 1));
        float raMM = 1e-4f * Mathf.Pow(10.0f, moldVdiGrade / 20.0f);              // VDI 3400: Ra = 0.1 um x 10^(grade / 20)
        float grainMM = Mathf.Max(moldGrainUM, 0.1f) * 1e-3f;
        float moldSlope = 1.41421356f * 1.25f * raMM / grainMM;                    // slope rms per axis, Gaussian surface
        float skinR = Mathf.Clamp(moldSkinRoughness, 0.04f, 1.0f);
        moldRaResultUM = raMM * 1000.0f;
        moldRoughnessResult = Mathf.Sqrt(Mathf.Min(Mathf.Sqrt(skinR * skinR * skinR * skinR + 2.0f * moldSlope * moldSlope), 1.0f));
        SetFloatAll("_CasePhys", physicalCase ? 1.0f : 0.0f);
        SetVectorAll("_MoldTex", new Vector4(moldSlope, grainMM, skinR * skinR, SpecForIor38(moldCompoundIndex)));
        float fillerMM = Mathf.Max(fillerSpacingUM, 0.1f) * 1e-3f;
        SetVectorAll("_Filler", new Vector4(fillerMM, Mathf.Clamp01(fillerExposedShare), Mathf.Min(fillerRadiusUM * 1e-3f, 0.45f * fillerMM), Mathf.Max(fillerBrightness, 0.0f)));
        SetFloatAll("_MarkDepth", Mathf.Max(laserMarkDepthUM, 0.0f) * 1e-3f * MmToUnit);
        EnsureLedSpectrum38();
        SetFloatAll("_LedVolume", ledClearVolume ? 1.0f : 0.0f);
        SetVectorAll("_LedEpoxy", new Vector4(Mathf.Max(ledEpoxyIndex, 1.01f), Mathf.Max(epoxyAbsorptionPerMM, 0.0f), Mathf.Max(ledDieSizeMM, 0.01f) * 0.5f * MmToUnit, physicalDieBrightness ? 1.0f : 0.0f));
        SetVectorAll("_LedSpec", _ledSpec38);
        SetVectorAll("_LedRgb", _ledRgb38);
        EnsureOba38();
        SetFloatAll("_PaperPhys", physicalPaper ? 1.0f : 0.0f);
        float fiberA = Mathf.Clamp(fiberSurfaceRoughness, 0.04f, 1.0f), inkA = Mathf.Clamp(inkRoughness, 0.04f, 1.0f);
        SetVectorAll("_PaperGloss", new Vector4(fiberA * fiberA, SpecForIor38(celluloseIndex), inkA * inkA, SpecForIor38(inkIndex)));
        SetVectorAll("_Oba", new Vector4(_obaPhi38, 350.0f, 18.0f, brightenerStrength > 0.0f ? 1.0f : 0.0f));
        EnsurePaperSlope38();
        traceShader.SetTexture(kernelMain, "_PaperSlope", _paperSlope38 != null ? (Texture)_paperSlope38 : Texture2D.blackTexture);

        // 36_0: movable light. Ball radiance = intensity / (pi r^2), so the light on the parts depends on intensity and
        // distance only (intensity / distance^2 in scene units), not on the ball size.
        bool moveLightOn = movableLight != MovableLightMode.Off && movableLightIntensity > 0.0f;
        float lightR = Mathf.Max(lightSizeMM, 0.05f) * 0.5f * MmToUnit;
        Vector3 lightKel = KelvinToLinearRgb(lightKelvin);
        Vector3 lightCol;
        int lightTypeId;   // shader: 0 = ball, 1 = spot, 2 = directional
        if (lightType == MovableLightType.Spot) { lightCol = lightKel * movableLightIntensity; lightTypeId = 1; }                    // 37_0: intensity x cone / distance^2
        else if (lightType == MovableLightType.Directional) { lightCol = lightKel * (movableLightIntensity * 0.5f); lightTypeId = 2; }   // = a spot 14 mm (1.41 units) away
        else { lightCol = lightKel * (movableLightIntensity / (Mathf.PI * lightR * lightR)); lightTypeId = 0; }
        float halfOuter = Mathf.Clamp(spotAngleDeg, 1.0f, 170.0f) * 0.5f * Mathf.Deg2Rad;
        float cosOuter = Mathf.Cos(halfOuter);
        float cosInner = Mathf.Max(Mathf.Cos(halfOuter * (1.0f - Mathf.Clamp01(spotSoftEdge))), cosOuter + 1e-5f);
        float cosSun = Mathf.Cos(Mathf.Clamp(directionalSoftnessDeg, 0.01f, 30.0f) * 0.5f * Mathf.Deg2Rad);
        SetIntAll("_MoveLightType", lightTypeId);
        SetVectorAll("_SpotDir", new Vector4(_moveLightAim.x, _moveLightAim.y, _moveLightAim.z, cosOuter));
        SetVectorAll("_SpotParams", new Vector4(cosInner, cosSun, 0.0f, 0.0f));
        SetFloatAll("_MoveLightOn", moveLightOn ? 1.0f : 0.0f);
        SetVectorAll("_MoveLightPos", new Vector4(_moveLightMM.x * MmToUnit, _moveLightMM.y * MmToUnit, _moveLightMM.z * MmToUnit, lightR));
        SetVectorAll("_MoveLightColor", new Vector4(lightCol.x, lightCol.y, lightCol.z, 0.0f));
        SetFloatAll("_MoveLightVisible", showLightBall ? 1.0f : 0.0f);

        // 34_0 phase 5: geometry, marking text, board
        SetFloatAll("_RealGeo34", realGeometry ? 1.0f : 0.0f);
        SetFloatAll("_LedRound34", Mathf.Max(ledEdgeRoundMM, 0.0f) * MmToUnit);
        SetFloatAll("_PinRound34", Mathf.Clamp01(pinRoundness));
        EnsureMarkTexture();
        traceShader.SetTexture(kernelMain, "_CaseMarkTex", _caseMarkTex);
        SetFloatAll("_MarkTexOn", realMarkingText ? 1.0f : 0.0f);
        SetFloatAll("_MarkAspect", (float)_caseMarkTex.height / _caseMarkTex.width);
        float pcbBottomY = caseTopY + Mathf.Max(pcbGapMM, 0.0f);
        float pcbT = Mathf.Max(pcbThicknessMM, 0.05f);
        SetFloatAll("_ShowPcb34", showPcb ? 1.0f : 0.0f);
        SetVectorAll("_PcbCenter", new Vector4(chipXZ.x, pcbBottomY + pcbT * 0.5f, chipXZ.y, 0.0f) * MmToUnit);
        SetVectorAll("_PcbHalf", new Vector4(Mathf.Max(pcbSizeMM.x, 0.5f) * 0.5f, pcbT * 0.5f, Mathf.Max(pcbSizeMM.y, 0.5f) * 0.5f, 0.0f) * MmToUnit);
        UpdatePackage42(surfaceRefY, sensorY, mousePos);
        UpdateLensA45(surfaceRefY, mousePos, lensY);
        // 34_0 phase 6: camera lens. 40_0 step 8: or the Unity Camera's Physical Camera settings
        float exposureMul40 = Mathf.Pow(2.0f, exposureEV);
        float apertureR40 = depthOfField ? Mathf.Max(apertureDiameterMM, 0.0f) * 0.5f * MmToUnit : 0.0f;
        float focusUnits40 = Mathf.Max(focusDistanceMM, 0.01f) * MmToUnit;
        float iso40 = Mathf.Max(sensorIso, 1.0f);
        PhysicalCamera40(ref exposureMul40, ref apertureR40, ref focusUnits40, ref iso40);
        SetFloatAll("_ApertureRadius", apertureR40);
        SetFloatAll("_FocusDist", focusUnits40);
        SetFloatAll("_AutoFocus", autoFocus ? 1.0f : 0.0f);

        // studio lights: squares facing the sensor area (fixed in the scene, they do not move with the mouse)
        Vector3 studioTarget = new Vector3(mouseStartXZ.x, surfaceRefY + 1.0f, mouseStartXZ.y);
        StudioLight[] lights = { keyLight, fillLight, rimLight };
        int nLights = 0;
        for (int i = 0; i < lights.Length; i++)
        {
            StudioLight sl = lights[i];
            if (!studioLights || _onlyMovableLight || sl == null || !sl.on || sl.intensity <= 0.0f) continue;   // 37_0: Spotlight Only
            float az = sl.azimuthDeg * Mathf.Deg2Rad;
            float el = Mathf.Clamp(sl.elevationDeg, 5.0f, 89.0f) * Mathf.Deg2Rad;
            Vector3 dir = new Vector3(Mathf.Cos(el) * Mathf.Cos(az), Mathf.Sin(el), Mathf.Cos(el) * Mathf.Sin(az));
            Vector3 pos = (studioTarget + dir * Mathf.Max(sl.distanceMM, 1.0f)) * MmToUnit;
            Vector3 n = -dir;
            Vector3 u = Vector3.Cross(n, Vector3.up).normalized;
            Vector3 v = Vector3.Cross(n, u).normalized;
            float half = Mathf.Max(sl.sizeMM, 0.1f) * 0.5f * MmToUnit;
            Vector3 col = KelvinToLinearRgb(sl.kelvin) * sl.intensity;
            _studioPos[nLights] = new Vector4(pos.x, pos.y, pos.z, 0.0f);
            _studioN[nLights] = new Vector4(n.x, n.y, n.z, 0.0f);
            _studioU[nLights] = new Vector4(u.x, u.y, u.z, half);
            _studioV[nLights] = new Vector4(v.x, v.y, v.z, half);
            _studioColor[nLights] = new Vector4(col.x, col.y, col.z, 0.0f);
            nLights++;
        }
        // 40_0 step 6: chance of picking each studio light = its share of the power (brightness x area), or equal
        float pickSum40 = 0.0f;
        for (int si = 0; si < nLights; si++)
        {
            Vector4 cl = _studioColor[si];
            float pw = studioLightsByPower ? Mathf.Max(0.2126f * cl.x + 0.7152f * cl.y + 0.0722f * cl.z, 1e-6f) * _studioU[si].w * _studioV[si].w : 1.0f;
            _studioPick[si] = new Vector4(pw, 0.0f, 0.0f, 0.0f);
            pickSum40 += pw;
        }
        float pickAcc40 = 0.0f;
        for (int si = 0; si < nLights; si++)
        {
            float pk = _studioPick[si].x / Mathf.Max(pickSum40, 1e-20f);
            pickAcc40 += pk;
            _studioPick[si] = new Vector4(pk, si == nLights - 1 ? 1.0f : pickAcc40, 0.0f, 0.0f);
        }
        SetVectorArrayAll("_StudioPick", _studioPick);
        // 40_0 steps 6, 7, 9: switches
        SetFloatAll("_LedDisk", ledAreaLight ? 1.0f : 0.0f);
        SetFloatAll("_RayCones", rayCones ? 1.0f : 0.0f);
        SetFloatAll("_GuideThrough", guidesThroughClear ? 1.0f : 0.0f);
        SetIntAll("_StudioCount", nLights);
        SetVectorArrayAll("_StudioPos", _studioPos);
        SetVectorArrayAll("_StudioN", _studioN);
        SetVectorArrayAll("_StudioU", _studioU);
        SetVectorArrayAll("_StudioV", _studioV);
        SetVectorArrayAll("_StudioColor", _studioColor);

        traceShader.SetTexture(kernelMain, "SensorImage", _sensorImage);
        traceShader.SetTexture(kernelMain, "AccumulationBuffer", _accumulationBuffer);

        SetMatrixAll("_CameraToWorld", _camera.cameraToWorldMatrix);
        SetMatrixAll("_CameraInverseProjection", _camera.projectionMatrix.inverse);

        int threadGroupsX = Mathf.CeilToInt(width / 8f);    // 33_0: 8 x 8 threads per group (was 32 x 32)
        int threadGroupsY = Mathf.CeilToInt(height / 8f);
        // 34_0: autofocus distance, found once per frame by a one-thread pass
        if (_focusBuf == null) { _focusBuf = new ComputeBuffer(1, sizeof(float)); _focusBuf.SetData(new float[] { focusDistanceMM * MmToUnit }); }
        if (depthOfField && autoFocus)
        {
            int kernelFocus = focusShader.FindKernel("CSFocus");
            focusShader.SetBuffer(kernelFocus, "_FocusBuf", _focusBuf);
            focusShader.SetTexture(kernelFocus, "_PaperHeight", _surfaceTex);
            focusShader.Dispatch(kernelFocus, 1, 1, 1);
            if (physicalCamera) AsyncGPUReadback.Request(_focusBuf, req => { if (!req.hasError) _lastFocusUnits40 = req.GetData<float>()[0]; });   // 40_0: magnification
        }
        traceShader.SetBuffer(kernelMain, "_FocusBuf", _focusBuf);
        EnsureCleanBuffers(width, height);   // 35_0: guide pictures and denoiser buffers
        traceShader.SetTexture(kernelMain, "GuideN", _guideN);
        traceShader.SetTexture(kernelMain, "GuideA", _guideA);
        traceShader.SetTexture(kernelMain, "GuideM", _guideM);   // 40_0 step 9
        traceShader.Dispatch(kernelMain, Mathf.CeilToInt(width / (8f * stepP)), Mathf.CeilToInt(height / (8f * stepP)), 1);

        // 35_0: denoiser passes (ping-pong between two buffers), step 1, 2, 4, 8, 16
        RenderTexture post = _accumulationBuffer;
        if (denoise)
        {
            int kernelDn = denoiseShader.FindKernel("CSDenoise");
            int passes = Mathf.Clamp(denoisePasses, 1, 5);
            float sigma = Mathf.Max(denoiseStrength, 0.1f) * 2.0f / Mathf.Sqrt(Mathf.Max(samplesAccumulated, 1));
            SetFloatAll("_DnColorSigma", sigma);
            denoiseShader.SetTexture(kernelDn, "_DnGuideN", _guideN);
            denoiseShader.SetTexture(kernelDn, "_DnGuideA", _guideA);
            denoiseShader.SetTexture(kernelDn, "_DnGuideM", _guideM);   // 40_0 step 9: per-pixel noise
            SetVectorAll("_DnVar", new Vector4(perPixelNoise ? 1.0f : 0.0f, Mathf.Max(samplesAccumulated, 1), Mathf.Max(denoiseStrength, 0.1f), 0.0f));
            RenderTexture src = _accumulationBuffer;
            for (int p = 0; p < passes; p++)
            {
                RenderTexture dst = (p % 2 == 0) ? _dnA : _dnB;
                SetIntAll("_DnStep", 1 << p);
                SetIntAll("_DnFirst", p == 0 ? 1 : 0);
                SetIntAll("_DnLast", p == passes - 1 ? 1 : 0);
                denoiseShader.SetTexture(kernelDn, "_DnSrc", src);
                denoiseShader.SetTexture(kernelDn, "_DnDst", dst);
                denoiseShader.Dispatch(kernelDn, threadGroupsX, threadGroupsY, 1);
                src = dst;
            }
            post = src;
        }

        // 34_0 phase 6: bloom (quarter size: bright parts, then blurred twice in each direction, narrow and wide)
        EnsureBloomBuffers(width, height);
        SetFloatAll("_Exposure", exposureMul40);
        if (bloomStrength > 0.0f)
        {
            int kernelBloomPre = postShader.FindKernel("CSBloomPre");
            int kernelBloomBlur = postShader.FindKernel("CSBloomBlur");
            int bgx = Mathf.CeilToInt(_bloomA.width / 8f), bgy = Mathf.CeilToInt(_bloomA.height / 8f);
            SetFloatAll("_BloomThreshold", Mathf.Max(bloomThreshold, 0.0f));
            postShader.SetTexture(kernelBloomPre, "_PostSrc", post);
            postShader.SetTexture(kernelBloomPre, "_BloomDst", _bloomA);
            postShader.Dispatch(kernelBloomPre, bgx, bgy, 1);
            int[,] passes = { { 1, 0 }, { 0, 1 }, { 3, 0 }, { 0, 3 } };
            for (int p = 0; p < 4; p++)
            {
                RenderTexture src = (p % 2 == 0) ? _bloomA : _bloomB, dst = (p % 2 == 0) ? _bloomB : _bloomA;
                SetIntsAll("_BlurDir", passes[p, 0], passes[p, 1]);
                postShader.SetTexture(kernelBloomBlur, "_BloomSrc", src);
                postShader.SetTexture(kernelBloomBlur, "_BloomDst", dst);
                postShader.Dispatch(kernelBloomBlur, bgx, bgy, 1);
            }
        }

        int kernelFinal = postShader.FindKernel("CSFinal");
        postShader.SetTexture(kernelFinal, "_BloomTex", _bloomA);
        SetFloatAll("_BloomStrength", Mathf.Max(bloomStrength, 0.0f));
        SetFloatAll("_Vignette", Mathf.Clamp01(vignette));
        SetFloatAll("_ChromAb", Mathf.Max(chromaticAberration, 0.0f));
        Vector3 wbRef = KelvinToLinearRgb(6500.0f), wbNow = KelvinToLinearRgb(whiteBalanceK);
        Vector3 wbGain = new Vector3(wbNow.x / wbRef.x, wbNow.y / wbRef.y, wbNow.z / wbRef.z);
        wbGain /= Mathf.Max(wbGain.y, 1e-4f);
        SetFloatAll("_Exposure", exposureMul40);
        SetVectorAll("_WhiteBalance", new Vector4(wbGain.x, wbGain.y, wbGain.z, 1.0f));
        SetIntAll("_ToneMapper", (int)toneMapper);
        // 40_0 step 8: the camera sensor takes the picture first (Bayer photosites, noise, ADC); CSFinal demosaics it
        bool sensorOn40 = cameraSensor && !furnaceTest;
        EnsureRaw40(width, height);
        SetVectorAll("_CamSensor", new Vector4(Mathf.Max(fullWellElectrons, 100.0f), Mathf.Max(readNoiseElectrons, 0.0f), iso40 / Mathf.Max(baseIso, 1.0f), sensorOn40 ? 1.0f : 0.0f));
        SetVectorAll("_CamAdc", new Vector4((1 << Mathf.Clamp(adcBits, 8, 16)) - 1, Mathf.Abs(noiseSeed), 0.0f, 0.0f));
        if (sensorOn40)
        {
            int kernelRaw = postShader.FindKernel("CSCameraRaw");
            postShader.SetTexture(kernelRaw, "_PostSrc", post);
            postShader.SetTexture(kernelRaw, "_BloomTex", _bloomA);
            postShader.SetTexture(kernelRaw, "_RawDst", _raw40);
            postShader.Dispatch(kernelRaw, threadGroupsX, threadGroupsY, 1);
        }
        postShader.SetTexture(kernelFinal, "_RawSrc", _raw40);
        // 40_0 step 10: photo comparison and the furnace view
        bool photoOn40 = referencePhoto != null && photoView != PhotoView.Off;
        SetVectorAll("_PhotoMode", new Vector4(photoOn40 ? (float)(int)photoView : 0.0f, photoSplit, differenceGain, photoIsLinear ? 1.0f : 0.0f));
        SetVectorAll("_PhotoMode2", new Vector4(Mathf.Pow(2.0f, photoExposureEV), PhotoNeedsEncode40() ? 1.0f : 0.0f, 0.0f, 0.0f));
        SetFloatAll("_FurnaceView", furnaceTest ? 1.0f : 0.0f);
        postShader.SetTexture(kernelFinal, "_PhotoTex", referencePhoto != null ? (Texture)referencePhoto : Texture2D.blackTexture);
        postShader.SetTexture(kernelFinal, "_PostSrc", post);
        postShader.SetTexture(kernelFinal, "Result", _targetBuffer);
        postShader.Dispatch(kernelFinal, threadGroupsX, threadGroupsY, 1);
        if (_comparePending40 && !_previewNow) ComparePhoto40(kernelFinal, threadGroupsX, threadGroupsY);   // 40_0 step 10
        if (_furnacePending40 && !_previewNow) MeasureFurnace40(post);

        Graphics.Blit(_targetBuffer, destination);

        // 35_0: save the screenshot once the picture is clean enough (never from a preview frame)
        if (_shotPending && !_previewNow && samplesAccumulated >= Mathf.Max(screenshotSamples, 1)) SaveScreenshot(post);
    }

    // 33_0: studio light data sent to the shader (3 slots)
    private readonly Vector4[] _studioPos = new Vector4[3], _studioN = new Vector4[3], _studioU = new Vector4[3],
                               _studioV = new Vector4[3], _studioColor = new Vector4[3];
    private readonly Vector4[] _studioPick = new Vector4[3];   // 40_0 step 6: x = chance, y = cumulative chance
    // 33_0: color of a glowing body at this temperature, linear RGB, brightest channel = 1 (fit by T. Helland)
    private static Vector3 KelvinToLinearRgb(float kelvin)
    {
        float t = Mathf.Clamp(kelvin, 1000.0f, 40000.0f) / 100.0f;
        float r, g, b;
        if (t <= 66.0f) { r = 255.0f; g = 99.4708025861f * Mathf.Log(t) - 161.1195681661f; }
        else { r = 329.698727446f * Mathf.Pow(t - 60.0f, -0.1332047592f); g = 288.1221695283f * Mathf.Pow(t - 60.0f, -0.0755148492f); }
        if (t >= 66.0f) b = 255.0f;
        else if (t <= 19.0f) b = 0.0f;
        else b = 138.5177312231f * Mathf.Log(t - 10.0f) - 305.0447927307f;
        Vector3 c = new Vector3(Mathf.Clamp01(r / 255.0f), Mathf.Clamp01(g / 255.0f), Mathf.Clamp01(b / 255.0f));
        c = new Vector3(Mathf.Pow(c.x, 2.2f), Mathf.Pow(c.y, 2.2f), Mathf.Pow(c.z, 2.2f));   // display values -> linear
        return c / Mathf.Max(Mathf.Max(c.x, c.y), Mathf.Max(c.z, 1e-4f));
    }

    // ---- 36_0 helpers: movable light ----
    private Vector3 _moveLightMM, _lastMoveLightMM;
    private MovableLightMode _lastLightMode;
    private Vector3 _moveLightAim = Vector3.down, _lastMoveLightAim = Vector3.down;   // 37_0
    private MovableLightType _lastLightType;
    private bool _onlyMovableLight;

    // 37_0: the aim point in scene mm
    private Vector3 AimPointMM()
    {
        return new Vector3(mouseStartXZ.x, patchCenter.y, mouseStartXZ.y) + aimPointMM;
    }

    // 37_0: the direction the spot / directional light points (unit, from the light toward the scene)
    private Vector3 ComputeMovableLightAim(Vector3 lightMM)
    {
        Vector3 a;
        if (spotAim == SpotAim.ObjectRotation && movableLight == MovableLightMode.FollowObject && lightObject != null) a = lightObject.forward;
        else if (spotAim == SpotAim.Angles)
        {
            float yaw = aimYawDeg * Mathf.Deg2Rad, pitch = aimPitchDeg * Mathf.Deg2Rad;
            a = new Vector3(Mathf.Cos(pitch) * Mathf.Sin(yaw), Mathf.Sin(pitch), Mathf.Cos(pitch) * Mathf.Cos(yaw));
        }
        else a = AimPointMM() - lightMM;
        return a.sqrMagnitude > 1e-12f ? a.normalized : Vector3.down;
    }

    // light center in scene mm (the Inspector shows mm; the shader gets units)
    private Vector3 ComputeMovableLightMM()
    {
        Vector3 baseMM = new Vector3(mouseStartXZ.x, patchCenter.y, mouseStartXZ.y);   // paper spot under the sensor at the start
        switch (movableLight)
        {
            case MovableLightMode.FollowObject:
                if (lightObject != null) return lightObject.position / MmToUnit;
                return baseMM + lightPositionMM;
            case MovableLightMode.Orbit:
                float a = Time.time * orbitSpeedDegPerSec * Mathf.Deg2Rad;
                return baseMM + new Vector3(Mathf.Cos(a) * orbitRadiusMM, orbitHeightMM, Mathf.Sin(a) * orbitRadiusMM);
            default:
                return baseMM + lightPositionMM;
        }
    }

    private void UpdateMovableLightKeys()
    {
        if (!moveLightWithKeys || movableLight != MovableLightMode.Position || !Application.isPlaying) return;
        Vector3 d = Vector3.zero;
        if (Input.GetKey(KeyCode.RightArrow)) d.x += 1.0f;
        if (Input.GetKey(KeyCode.LeftArrow)) d.x -= 1.0f;
        if (Input.GetKey(KeyCode.UpArrow)) d.z += 1.0f;
        if (Input.GetKey(KeyCode.DownArrow)) d.z -= 1.0f;
        if (Input.GetKey(KeyCode.PageUp)) d.y += 1.0f;
        if (Input.GetKey(KeyCode.PageDown)) d.y -= 1.0f;
        if (d != Vector3.zero) lightPositionMM += d * (lightKeySpeedMMPerSec * Time.unscaledDeltaTime);
    }

    [ContextMenu("Create Movable Light Object")]
    private void CreateMovableLightObject()
    {
        var go = new GameObject("Movable Light (beauty)");
        Vector3 posMM = ComputeMovableLightMM();
        go.transform.position = posMM * MmToUnit;
        go.transform.rotation = Quaternion.LookRotation(ComputeMovableLightAim(posMM), Mathf.Abs(ComputeMovableLightAim(posMM).y) > 0.99f ? Vector3.forward : Vector3.up);   // 37_0: blue arrow = aim
        lightObject = go.transform;
        movableLight = MovableLightMode.FollowObject;
#if UNITY_EDITOR
        UnityEditor.Undo.RegisterCreatedObjectUndo(go, "Create Movable Light Object");
        UnityEditor.Selection.activeGameObject = go;
#endif
    }

    // Scene view: yellow lamp, with its cone (spot), parallel rays (directional) or a line down to the paper (ball)
    private void OnDrawGizmos()
    {
        if (movableLight == MovableLightMode.Off) return;
        Vector3 pMM = Application.isPlaying ? _moveLightMM : ComputeMovableLightMM();
        Vector3 aim = Application.isPlaying ? _moveLightAim : ComputeMovableLightAim(pMM);
        Vector3 p = pMM * MmToUnit;
        Gizmos.color = new Color(1.0f, 0.85f, 0.2f, 1.0f);
        Gizmos.DrawWireSphere(p, Mathf.Max(lightSizeMM, 0.05f) * 0.5f * MmToUnit);
        if (lightType == MovableLightType.PointBall)
        {
            Gizmos.DrawLine(p, new Vector3(p.x, patchCenter.y * MmToUnit, p.z));
            return;
        }
        float len = Mathf.Max(Vector3.Distance(pMM, AimPointMM()), 2.0f) * MmToUnit;
        Vector3 t = Vector3.Cross(aim, Mathf.Abs(aim.y) > 0.99f ? Vector3.forward : Vector3.up).normalized;
        Vector3 b = Vector3.Cross(aim, t);
        if (lightType == MovableLightType.Directional)
        {
            float w = 0.3f * len;
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                    Gizmos.DrawLine(p + (t * i + b * j) * w, p + (t * i + b * j) * w + aim * len);
            return;
        }
        float rad = Mathf.Tan(Mathf.Clamp(spotAngleDeg, 1.0f, 170.0f) * 0.5f * Mathf.Deg2Rad) * len;
        Vector3 end = p + aim * len;
        Vector3 prev = end + t * rad;
        for (int k = 1; k <= 24; k++)
        {
            float a = k * Mathf.PI * 2.0f / 24.0f;
            Vector3 q = end + (t * Mathf.Cos(a) + b * Mathf.Sin(a)) * rad;
            Gizmos.DrawLine(prev, q);
            if (k % 6 == 0) Gizmos.DrawLine(p, q);
            prev = q;
        }
    }

    // ---- 35_0 helpers ----
    private RenderTexture _guideN, _guideA, _dnA, _dnB;
    private bool _previewNow;
    private float _lastMoveTime = -100.0f;
    private bool _shotPending;
    private string _shotMessage = "";
    private float _shotMessageTime = -100.0f;

    private static RenderTexture MakeRT(int w, int h, RenderTextureFormat f)
    {
        var rt = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear)
            { enableRandomWrite = true, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        rt.Create();
        return rt;
    }

    private void EnsureCleanBuffers(int width, int height)
    {
        if (_guideN != null && _guideN.width == width && _guideN.height == height) return;
        if (_guideN != null) _guideN.Release();
        if (_guideA != null) _guideA.Release();
        if (_dnA != null) _dnA.Release();
        if (_dnB != null) _dnB.Release();
        if (_guideM != null) _guideM.Release();
        _guideN = MakeRT(width, height, RenderTextureFormat.ARGBFloat);
        _guideM = MakeRT(width, height, RenderTextureFormat.ARGBFloat);   // 40_0 step 9: luminance moments
        _guideA = MakeRT(width, height, RenderTextureFormat.ARGBHalf);
        _dnA = MakeRT(width, height, RenderTextureFormat.ARGBFloat);
        _dnB = MakeRT(width, height, RenderTextureFormat.ARGBFloat);
        _currentSample = 0;
    }

    [ContextMenu("Save Beauty Screenshot")]
    private void RequestScreenshot()
    {
        if (!Application.isPlaying) { Debug.LogWarning("Save Beauty Screenshot works in Play mode."); return; }
        _shotPending = true;
        _shotMessage = "";
    }

    // Saves the shown picture as PNG (and the full-range picture as EXR) in <project>/Screenshots
    private void SaveScreenshot(RenderTexture hdr)
    {
        _shotPending = false;
        string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots"));
        System.IO.Directory.CreateDirectory(dir);
        string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string png = System.IO.Path.Combine(dir, "Beauty_" + stamp + ".png");
        RenderTexture prev = RenderTexture.active;
        try
        {
            int w = _targetBuffer.width, h = _targetBuffer.height;
            RenderTexture.active = _targetBuffer;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false, true);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply(false);
            System.IO.File.WriteAllBytes(png, tex.EncodeToPNG());
            Destroy(tex);
            if (saveExr)
            {
                RenderTexture.active = hdr;
                var texF = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
                texF.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                texF.Apply(false);
                System.IO.File.WriteAllBytes(System.IO.Path.ChangeExtension(png, ".exr"), texF.EncodeToEXR(Texture2D.EXRFlags.CompressZIP));
                Destroy(texF);
            }
            _shotMessage = "Saved " + png;
            Debug.Log("Beauty screenshot saved: " + png);
        }
        catch (System.Exception ex)
        {
            _shotMessage = "Screenshot failed: " + ex.Message;
            Debug.LogError(_shotMessage);
        }
        finally { RenderTexture.active = prev; }
        _shotMessageTime = Time.unscaledTime;
    }

    private void OnGUI()
    {
        DrawRegions41();   // 41_0
        if (!showStats) return;
        string line = (_previewNow ? "Preview (moving)" : "Beauty") + "   samples: " + samplesAccumulated;
        if (environmentSampling && environmentTableStatus.Length > 0 && !environmentTableStatus.StartsWith("ready"))   // 40_0
            line += "   environment table: " + environmentTableStatus;
        if (physicalCamera && physicalCameraResult.Length > 0) line += "   " + physicalCameraResult;
        if (furnaceTest) line += "   FURNACE TEST";
        if (cameraResponse && !_camCcmOk41 && cameraResponseResult.Length > 0) line += "   camera response: " + cameraResponseResult;   // 41_0
        if (datasheetPackage && packageStatus.Contains("NOT")) line += "   package: " + packageStatus;   // 42_0
        if (lensFromDatasheet && lensReferencePlaneMM < 0.0f) line += "   lens reference plane below the paper";   // 42_0
        if (_shotPending) line += "   screenshot at " + screenshotSamples + " - keep the camera still";
        else if (_shotMessage.Length > 0 && Time.unscaledTime - _shotMessageTime < 6.0f) line += "   " + _shotMessage;
        GUI.color = Color.black;
        GUI.Label(new Rect(11, 11, 1400, 24), line);
        GUI.color = Color.white;
        GUI.Label(new Rect(10, 10, 1400, 24), line);
    }

    // ---- 38_0 helpers: physical materials (roadmap steps 3-5) ----
    private static float SpecForIor38(float n) { float r = (n - 1.0f) / (n + 1.0f); return r * r / 0.04f; }   // F0 / 0.04 in air

    private Vector4 _ledSpec38, _ledRgb38;
    private float _ledKeyPeak38 = -1.0f, _ledKeyFwhm38 = -1.0f;

    // Step 4: the LED spectrum, a Gaussian (peak, FWHM). Scaled so that at a 650 nm peak it has the luminance of the
    // 37_0 display color (1, 0.08, 0.05): the same paper brightness as before. Other peaks keep the same radiant power,
    // so their brightness follows the eye (850 nm: invisible). RGB mode: the spectrum's RGB, out-of-gamut parts clipped.
    private void EnsureLedSpectrum38()
    {
        float pk = ledViewPeakNm, fw = Mathf.Max(ledSpectrumFwhmNm, 1.0f);
        if (pk == _ledKeyPeak38 && fw == _ledKeyFwhm38) return;
        _ledKeyPeak38 = pk;
        _ledKeyFwhm38 = fw;
        double s = fw / 2.3548200;
        double norm = 1.0 / (s * System.Math.Sqrt(2.0 * System.Math.PI));
        double y650 = 0.0, y = 0.0, r = 0.0, g = 0.0, b = 0.0;
        for (int i = 0; i < 400; i++)
        {
            double l = 380.0 + i + 0.5;
            double g650 = norm * System.Math.Exp(-0.5 * ((l - 650.0) / s) * ((l - 650.0) / s));
            double gp = norm * System.Math.Exp(-0.5 * ((l - pk) / s) * ((l - pk) / s));
            double yb = 0.821 * Lobe38(l, 568.8, 46.9, 40.5) + 0.286 * Lobe38(l, 530.9, 16.3, 31.1);   // CIE y-bar (same fit as the shader)
            y650 += g650 * yb;
            y += gp * yb;
            Vector3 c = LinearRgbAt38(l);
            r += gp * c.x;
            g += gp * c.y;
            b += gp * c.z;
        }
        double yDisplay = 0.2126 * 1.0 + 0.7152 * 0.08 + 0.0722 * 0.05;
        double P = yDisplay / System.Math.Max(y650, 1e-12);
        _ledSpec38 = new Vector4(pk, (float)s, (float)(P * norm), 0.0f);
        var rgb = new Vector3((float)System.Math.Max(P * r, 0.0), (float)System.Math.Max(P * g, 0.0), (float)System.Math.Max(P * b, 0.0));
        float yClip = 0.2126f * rgb.x + 0.7152f * rgb.y + 0.0722f * rgb.z;
        if (yClip > 1e-9f) rgb *= (float)(P * y) / yClip;   // keep the spectrum's luminance after clipping
        _ledRgb38 = new Vector4(rgb.x, rgb.y, rgb.z, 0.0f);
        ledViewLuminanceResult = (float)(P * y / yDisplay);
    }

    private float _obaPhi38, _obaKeyB38 = -1.0f, _obaKeyK38 = -1.0f;

    // Step 5: brightener strength phi (absorbed share at the peak x quantum yield) that gives the chosen extra radiance
    // factor b at 437 nm under the white light: phi = b W(437) / (e(437) x integral (lx / 437) a(lx) W(lx) dlx).
    // Absorption a: Gaussian at 350 nm, sigma 18 nm (stilbene brighteners); emission e: peak 437 nm, normalized.
    private void EnsureOba38()
    {
        float bS = Mathf.Max(brightenerStrength, 0.0f), k = _whiteShape38.w;
        if (bS == _obaKeyB38 && k == _obaKeyK38) return;
        _obaKeyB38 = bS;
        _obaKeyK38 = k;
        double den = 0.0;
        for (int i = 0; i < 200; i++)
        {
            double lx = 250.0 + i + 0.5;
            double a = System.Math.Exp(-0.5 * ((lx - 350.0) / 18.0) * ((lx - 350.0) / 18.0));
            den += (lx / 437.0) * a * WhiteAt38(lx);
        }
        double e437 = 1.0 / (System.Math.Sqrt(2.0 * System.Math.PI) * 24.0);
        _obaPhi38 = (float)(bS * WhiteAt38(437.0) / System.Math.Max(e437 * den, 1e-12));
        brightenerQuantumYieldResult = _obaPhi38 / 0.8f;
    }

    // the white light (shaped blackbody of step 2) at one wavelength, same as WhiteAt38 in the shader
    private double WhiteAt38(double l)
    {
        Vector3 bs = Basis38(l);
        return Planck38(l, _whiteShape38.w) * (_whiteShape38.x * bs.x + _whiteShape38.y * bs.y + _whiteShape38.z * bs.z);
    }

    private Texture2D _paperSlope38, _paperSlopeSrc38;
    private Surface_SimulationSensor_Base_1_0 _paperSlopeSurf38;
    private int _paperSlopeVer38 = int.MinValue;

    // Step 5: slope moments of the paper height map (dh/dx, dh/dz, (dh/dx)^2, (dh/dz)^2), central differences across the
    // repeating tile, with box-filtered mips (moments average exactly). The shader reads them at the pixel size
    // (LEAN mapping, Olano & Baker 2010): mean slope = shading normal, slope variance -> GGX roughness.
    private void EnsurePaperSlope38()
    {
        if (_surfaceTex == null) return;
        if (_paperSlope38 != null && _paperSlopeSrc38 == _surfaceTex && _paperSlopeSurf38 == _lastSurface && _paperSlopeVer38 == _lastSurfaceVersion) return;
        int n = _surfaceTex.width;
        var h = _surfaceTex.GetPixelData<float>(0);
        float inv2 = 1.0f / (2.0f * Surface_SimulationSensor_Base_1_0.TexelMM * MmToUnit);
        if (_paperSlope38 == null || _paperSlope38.width != n)
        {
            if (_paperSlope38 != null) DestroyImmediate(_paperSlope38);
            _paperSlope38 = new Texture2D(n, n, TextureFormat.RGBAFloat, true, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
        }
        var cur = new Vector4[n * n];
        double sum2 = 0.0;
        for (int z = 0; z < n; z++)
        {
            int zp = (z + 1) % n, zm = (z + n - 1) % n;
            for (int x = 0; x < n; x++)
            {
                int xp = (x + 1) % n, xm = (x + n - 1) % n;
                float sx = (h[z * n + xp] - h[z * n + xm]) * inv2;
                float sz = (h[zp * n + x] - h[zm * n + x]) * inv2;
                cur[z * n + x] = new Vector4(sx, sz, sx * sx, sz * sz);
                sum2 += 0.5 * (sx * sx + sz * sz);
            }
        }
        _paperSlope38.SetPixelData(cur, 0);
        int size = n;
        for (int mip = 1; size > 1; mip++)
        {
            int s2 = size / 2;
            var next = new Vector4[s2 * s2];
            for (int z = 0; z < s2; z++)
                for (int x = 0; x < s2; x++)
                    next[z * s2 + x] = 0.25f * (cur[2 * z * size + 2 * x] + cur[2 * z * size + 2 * x + 1]
                                              + cur[(2 * z + 1) * size + 2 * x] + cur[(2 * z + 1) * size + 2 * x + 1]);
            _paperSlope38.SetPixelData(next, mip);
            cur = next;
            size = s2;
        }
        _paperSlope38.Apply(false, false);
        _paperSlopeSrc38 = _surfaceTex;
        _paperSlopeSurf38 = _lastSurface;
        _paperSlopeVer38 = _lastSurfaceVersion;
        paperSlopeRmsResult = (float)System.Math.Sqrt(sum2 / ((double)n * n));
    }

    // ---- 38_0 helpers: physical light (roadmap steps 1 + 2) ----
    private ComputeBuffer _ggxLut38;
    private Matrix4x4 _rgbToCoef38 = Matrix4x4.identity;
    private Vector4 _whiteShape38 = new Vector4(1.0f, 1.0f, 1.0f, 6504.0f);
    private float _spectralBuiltK38 = -1.0f;
    private const int Lut38 = 32;   // table size: 32 view angles x 32 roughness values (same as the shader)

    private void EnsurePhysicalLight38()
    {
        if (_ggxLut38 == null)
        {
            _ggxLut38 = new ComputeBuffer(Lut38 * Lut38 + Lut38, 16);
            _ggxLut38.SetData(BuildGgxLut38());
        }
        float k = Mathf.Clamp(spectralWhiteK, 1000.0f, 40000.0f);
        if (k != _spectralBuiltK38) { BuildSpectral38(k); _spectralBuiltK38 = k; }
    }

    // Smith Lambda for GGX (mu = cosine to the normal). Same as LambdaGgx38 in the shader.
    private static double LambdaGgx38(double mu, double a2)
    {
        double mu2 = System.Math.Max(mu * mu, 1e-8);
        return 0.5 * (-1.0 + System.Math.Sqrt(1.0 + a2 * (1.0 - mu2) / mu2));
    }

    // Step 1: directional albedo of single-scatter GGX with height-correlated G2, split for Fresnel:
    //   E_F(mu) = F0 x A(mu, rough) + F90 x B(mu, rough),  A = mean of (1 - w) G2/G1,  B = mean of w G2/G1,  w = (1 - V.H)^5
    // found by visible-normal sampling (1024 samples per entry, Hammersley points). Entries [mu + 32 x rough];
    // entries [1024 + rough] hold the cosine-weighted averages 2 * integral(A mu dmu) and the same for B.
    // Grid: mu = (i + 0.5) / 32, rough = 0.04 + 0.96 j / 31 (alpha = rough^2), as read by GgxLutAB38 / GgxLutAvg38.
    private static Vector4[] BuildGgxLut38()
    {
        const int S = 1024;
        var lut = new Vector4[Lut38 * Lut38 + Lut38];
        for (int ir = 0; ir < Lut38; ir++)
        {
            double r = 0.04 + 0.96 * ir / (Lut38 - 1);
            double a = r * r, a2 = a * a;
            double avgA = 0.0, avgB = 0.0;
            for (int im = 0; im < Lut38; im++)
            {
                double mu = (im + 0.5) / Lut38;
                double vx = System.Math.Sqrt(1.0 - mu * mu), vz = mu;   // view direction (vx, 0, vz)
                double lamV = LambdaGgx38(mu, a2);
                // stretched view (Heitz 2018)
                double hx = a * vx, hz = vz, hl = System.Math.Sqrt(hx * hx + hz * hz);
                hx /= hl; hz /= hl;
                // T1 = (-Vh.y, Vh.x, 0) / len = (0, 1, 0) because Vh.y = 0; T2 = Vh x T1
                double t2x = -hz, t2y = 0.0, t2z = hx;
                double sumA = 0.0, sumB = 0.0;
                for (int s = 0; s < S; s++)
                {
                    double u1 = (s + 0.5) / S;
                    double u2 = RadicalInverse38((uint)s);
                    double rr = System.Math.Sqrt(u1), ph = 2.0 * System.Math.PI * u2;
                    double p1 = rr * System.Math.Cos(ph), p2 = rr * System.Math.Sin(ph);
                    double sp = 0.5 * (1.0 + hz);
                    p2 = (1.0 - sp) * System.Math.Sqrt(System.Math.Max(1.0 - p1 * p1, 0.0)) + sp * p2;
                    double pn = System.Math.Sqrt(System.Math.Max(1.0 - p1 * p1 - p2 * p2, 0.0));
                    // Nh = p1 T1 + p2 T2 + pn Vh, with T1 = (0, 1, 0)
                    double nx = p2 * t2x + pn * hx, ny = p1 + p2 * t2y, nz = p2 * t2z + pn * hz;
                    double mx = a * nx, my = a * ny, mz = System.Math.Max(nz, 1e-6);
                    double ml = System.Math.Sqrt(mx * mx + my * my + mz * mz);
                    mx /= ml; my /= ml; mz /= ml;
                    double voh = vx * mx + vz * mz;
                    double lz = 2.0 * voh * mz - vz;   // L = reflect(-V, H), only its z is needed
                    if (lz <= 0.0 || voh <= 0.0) continue;
                    double g = (1.0 + lamV) / (1.0 + lamV + LambdaGgx38(lz, a2));   // G2 / G1(V)
                    double w = System.Math.Pow(1.0 - System.Math.Min(voh, 1.0), 5.0);
                    sumA += (1.0 - w) * g;
                    sumB += w * g;
                }
                float A = (float)(sumA / S), B = (float)(sumB / S);
                lut[ir * Lut38 + im] = new Vector4(A, B, 0.0f, 0.0f);
                avgA += A * mu;
                avgB += B * mu;
            }
            lut[Lut38 * Lut38 + ir] = new Vector4((float)(2.0 * avgA / Lut38), (float)(2.0 * avgB / Lut38), 0.0f, 0.0f);
        }
        return lut;
    }

    private static double RadicalInverse38(uint b)
    {
        b = (b << 16) | (b >> 16);
        b = ((b & 0x55555555u) << 1) | ((b & 0xAAAAAAAAu) >> 1);
        b = ((b & 0x33333333u) << 2) | ((b & 0xCCCCCCCCu) >> 2);
        b = ((b & 0x0F0F0F0Fu) << 4) | ((b & 0xF0F0F0F0u) >> 4);
        b = ((b & 0x00FF00FFu) << 8) | ((b & 0xFF00FF00u) >> 8);
        return b * 2.3283064365386963e-10;
    }

    // Step 2 spectral functions, the same as Basis38 / Planck38 / Cmf38 / XyzToSrgb38 in the shader.
    private static Vector3 Basis38(double l)
    {
        double sB = 1.0 / (1.0 + System.Math.Exp(-(l - 490.0) / 12.0));
        double sR = 1.0 / (1.0 + System.Math.Exp(-(l - 590.0) / 12.0));
        return new Vector3((float)sR, (float)(sB - sR), (float)(1.0 - sB));
    }

    private static double Planck38(double l, double T)
    {
        const double c2 = 1.438777e-2;
        return System.Math.Pow(560.0 / l, 5.0) * (System.Math.Exp(c2 / (560e-9 * T)) - 1.0) / (System.Math.Exp(c2 / (l * 1e-9 * T)) - 1.0);
    }

    private static double Lobe38(double l, double mu, double s1, double s2)
    {
        double t = (l - mu) / (l < mu ? s1 : s2);
        return System.Math.Exp(-0.5 * t * t);
    }

    private static Vector3 LinearRgbAt38(double l)   // CIE 1931 fit (Wyman 2013) -> linear sRGB
    {
        double x = 1.056 * Lobe38(l, 599.8, 37.9, 31.0) + 0.362 * Lobe38(l, 442.0, 16.0, 26.7) - 0.065 * Lobe38(l, 501.1, 20.4, 26.2);
        double y = 0.821 * Lobe38(l, 568.8, 46.9, 40.5) + 0.286 * Lobe38(l, 530.9, 16.3, 31.1);
        double z = 1.217 * Lobe38(l, 437.0, 11.8, 36.0) + 0.681 * Lobe38(l, 459.0, 26.0, 13.8);
        return new Vector3((float)( 3.2404542 * x - 1.5371385 * y - 0.4985314 * z),
                           (float)(-0.9692660 * x + 1.8760108 * y + 0.0415560 * z),
                           (float)( 0.0556434 * x - 0.2040259 * y + 1.0572252 * z));
    }

    // RGB of the spectrum light(lambda) x basis_j(lambda), summed over 380-780 nm in 1 nm steps -> 3 x 3 matrix
    private static double[,] BasisResponse38(double T, Vector3 shape)
    {
        var C = new double[3, 3];
        for (int i = 0; i < 400; i++)
        {
            double l = 380.0 + i + 0.5;
            Vector3 b = Basis38(l);
            double light = Planck38(l, T) * (shape.x * b.x + shape.y * b.y + shape.z * b.z);
            Vector3 rgb = LinearRgbAt38(l);
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    C[r, c] += rgb[r] * light * b[c];
        }
        return C;
    }

    private static double[,] Invert3x3_38(double[,] m)
    {
        double a = m[0, 0], b = m[0, 1], c = m[0, 2], d = m[1, 0], e = m[1, 1], f = m[1, 2], g = m[2, 0], h = m[2, 1], k = m[2, 2];
        double det = a * (e * k - f * h) - b * (d * k - f * g) + c * (d * h - e * g);
        double id = 1.0 / det;
        return new double[3, 3] {
            { (e * k - f * h) * id, (c * h - b * k) * id, (b * f - c * e) * id },
            { (f * g - d * k) * id, (a * k - c * g) * id, (c * d - a * f) * id },
            { (d * h - e * g) * id, (b * g - a * h) * id, (a * e - b * d) * id } };
    }

    // Step 2: the white light is a blackbody shaped by the basis (weights g) so it is exactly sRGB white (1, 1, 1);
    // then _RgbToCoef = inverse of the basis response under that light: RGB -> spectrum -> RGB returns the same color,
    // and grey RGB values become flat spectra.
    private void BuildSpectral38(float kelvin)
    {
        double[,] C0 = BasisResponse38(kelvin, Vector3.one);   // a flat-weight blackbody
        double[,] C0i = Invert3x3_38(C0);
        var g = new Vector3((float)(C0i[0, 0] + C0i[0, 1] + C0i[0, 2]),
                            (float)(C0i[1, 0] + C0i[1, 1] + C0i[1, 2]),
                            (float)(C0i[2, 0] + C0i[2, 1] + C0i[2, 2]));
        double[,] Ci = Invert3x3_38(BasisResponse38(kelvin, g));
        var M = Matrix4x4.identity;
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                M[r, c] = (float)Ci[r, c];
        _rgbToCoef38 = M;
        _whiteShape38 = new Vector4(g.x, g.y, g.z, kelvin);
    }

    // ---- 34_0 helpers ----
    private RenderTexture _bloomA, _bloomB;
    private ComputeBuffer _focusBuf;
    private Texture2D _caseMarkTex;
    private string _markKey;

    private void EnsureBloomBuffers(int width, int height)
    {
        int bw = Mathf.Max(width / 4, 1), bh = Mathf.Max(height / 4, 1);
        if (_bloomA != null && _bloomA.width == bw && _bloomA.height == bh) return;
        if (_bloomA != null) _bloomA.Release();
        if (_bloomB != null) _bloomB.Release();
        _bloomA = new RenderTexture(bw, bh, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        _bloomB = new RenderTexture(bw, bh, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        _bloomA.Create();
        _bloomB.Create();
    }

    // 5 x 7 dot font, one byte per row (bit 4 = left column)
    private static readonly System.Collections.Generic.Dictionary<char, byte[]> Font5x7 = new System.Collections.Generic.Dictionary<char, byte[]>
    {
        {'0', new byte[]{0x0E,0x11,0x13,0x15,0x19,0x11,0x0E}}, {'1', new byte[]{0x04,0x0C,0x04,0x04,0x04,0x04,0x0E}},
        {'2', new byte[]{0x0E,0x11,0x01,0x02,0x04,0x08,0x1F}}, {'3', new byte[]{0x1F,0x02,0x04,0x02,0x01,0x11,0x0E}},
        {'4', new byte[]{0x02,0x06,0x0A,0x12,0x1F,0x02,0x02}}, {'5', new byte[]{0x1F,0x10,0x1E,0x01,0x01,0x11,0x0E}},
        {'6', new byte[]{0x06,0x08,0x10,0x1E,0x11,0x11,0x0E}}, {'7', new byte[]{0x1F,0x01,0x02,0x04,0x08,0x08,0x08}},
        {'8', new byte[]{0x0E,0x11,0x11,0x0E,0x11,0x11,0x0E}}, {'9', new byte[]{0x0E,0x11,0x11,0x0F,0x01,0x02,0x0C}},
        {'A', new byte[]{0x0E,0x11,0x11,0x1F,0x11,0x11,0x11}}, {'B', new byte[]{0x1E,0x11,0x11,0x1E,0x11,0x11,0x1E}},
        {'C', new byte[]{0x0E,0x11,0x10,0x10,0x10,0x11,0x0E}}, {'D', new byte[]{0x1C,0x12,0x11,0x11,0x11,0x12,0x1C}},
        {'E', new byte[]{0x1F,0x10,0x10,0x1E,0x10,0x10,0x1F}}, {'F', new byte[]{0x1F,0x10,0x10,0x1E,0x10,0x10,0x10}},
        {'G', new byte[]{0x0E,0x11,0x10,0x17,0x11,0x11,0x0F}}, {'H', new byte[]{0x11,0x11,0x11,0x1F,0x11,0x11,0x11}},
        {'I', new byte[]{0x0E,0x04,0x04,0x04,0x04,0x04,0x0E}}, {'J', new byte[]{0x07,0x02,0x02,0x02,0x02,0x12,0x0C}},
        {'K', new byte[]{0x11,0x12,0x14,0x18,0x14,0x12,0x11}}, {'L', new byte[]{0x10,0x10,0x10,0x10,0x10,0x10,0x1F}},
        {'M', new byte[]{0x11,0x1B,0x15,0x15,0x11,0x11,0x11}}, {'N', new byte[]{0x11,0x11,0x19,0x15,0x13,0x11,0x11}},
        {'O', new byte[]{0x0E,0x11,0x11,0x11,0x11,0x11,0x0E}}, {'P', new byte[]{0x1E,0x11,0x11,0x1E,0x10,0x10,0x10}},
        {'Q', new byte[]{0x0E,0x11,0x11,0x11,0x15,0x12,0x0D}}, {'R', new byte[]{0x1E,0x11,0x11,0x1E,0x14,0x12,0x11}},
        {'S', new byte[]{0x0F,0x10,0x10,0x0E,0x01,0x01,0x1E}}, {'T', new byte[]{0x1F,0x04,0x04,0x04,0x04,0x04,0x04}},
        {'U', new byte[]{0x11,0x11,0x11,0x11,0x11,0x11,0x0E}}, {'V', new byte[]{0x11,0x11,0x11,0x11,0x11,0x0A,0x04}},
        {'W', new byte[]{0x11,0x11,0x11,0x15,0x15,0x15,0x0A}}, {'X', new byte[]{0x11,0x11,0x0A,0x04,0x0A,0x11,0x11}},
        {'Y', new byte[]{0x11,0x11,0x11,0x0A,0x04,0x04,0x04}}, {'Z', new byte[]{0x1F,0x01,0x02,0x04,0x08,0x10,0x1F}},
        {'-', new byte[]{0x00,0x00,0x00,0x1F,0x00,0x00,0x00}}, {'.', new byte[]{0x00,0x00,0x00,0x00,0x00,0x0C,0x0C}},
    };

    // 34_0: the two marking lines as a small picture (1 = ink). Rebuilt only when the text changes.
    private void EnsureMarkTexture()
    {
        string l1 = (markingLine1 ?? "").ToUpperInvariant(), l2 = (markingLine2 ?? "").ToUpperInvariant();
        string key = l1 + "\n" + l2;
        if (_caseMarkTex != null && key == _markKey) return;
        _markKey = key;
        const int S = 4;   // texels per font dot (smooth edges with bilinear filtering)
        int cols = Mathf.Max(Mathf.Max(l1.Length, l2.Length), 1);
        int wDots = 1 + cols * 6, hDots = 17;
        int w = wDots * S, h = hDots * S;
        if (_caseMarkTex == null || _caseMarkTex.width != w || _caseMarkTex.height != h)
        {
            if (_caseMarkTex != null) Destroy(_caseMarkTex);
            _caseMarkTex = new Texture2D(w, h, TextureFormat.R8, true, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };   // 40_0 step 7: with mips
        }
        var px = new Color32[w * h];
        string[] lines = { l1, l2 };
        for (int li = 0; li < 2; li++)
            for (int ci = 0; ci < lines[li].Length; ci++)
            {
                if (!Font5x7.TryGetValue(lines[li][ci], out byte[] g)) continue;
                for (int r = 0; r < 7; r++)
                    for (int c = 0; c < 5; c++)
                    {
                        if (((g[r] >> (4 - c)) & 1) == 0) continue;
                        int dotX = 1 + ci * 6 + c, dotTop = 1 + li * 8 + r;
                        int y0 = (hDots - 1 - dotTop) * S, x0 = dotX * S;
                        for (int yy = 0; yy < S; yy++)
                            for (int xx = 0; xx < S; xx++)
                                px[(y0 + yy) * w + x0 + xx] = new Color32(255, 255, 255, 255);
                    }
            }
        _caseMarkTex.SetPixels32(px);
        _caseMarkTex.Apply(true);   // 40_0 step 7: rebuild the mips
    }

    private static Vector4 ColorToVector(Color c)
    {
        return new Vector4(c.r, c.g, c.b, c.a);
    }

    private void EnsureSensorImage()
    {
        int w = Mathf.Clamp(gridCells.x, 1, 256);
        int h = Mathf.Clamp(gridCells.y, 1, 256);
        if (_sensorImage == null || _sensorImage.width != w || _sensorImage.height != h)
        {
            if (_sensorImage != null) _sensorImage.Release();
            _sensorImage = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = true,
                filterMode = FilterMode.Point
            };
            _sensorImage.Create();
            _sensorSample = 0;
        }
    }

    private void EnsureBuffersCreated(int width, int height)
    {
        if (_targetBuffer == null || _targetBuffer.width != width || _targetBuffer.height != height)
        {
            if (_targetBuffer != null) _targetBuffer.Release();
            _targetBuffer = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
            _targetBuffer.Create();
        }

        if (_accumulationBuffer == null || _accumulationBuffer.width != width || _accumulationBuffer.height != height)
        {
            if (_accumulationBuffer != null) _accumulationBuffer.Release();
            _accumulationBuffer = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
            _accumulationBuffer.Create();
            _currentSample = 0;
        }
    }

    // ---- 40_0 helpers: roadmap steps 6-10 ----
    private const int EnvW40 = 256, EnvH40 = 128;   // step 6: environment table size (u x v)
    private RenderTexture _envBake40;
    private ComputeBuffer _envMarg40, _envCond40, _envPdf40;
    private string _envKey40;
    private bool _envReady40;
    private int _envGen40;
    private RenderTexture _raw40, _guideM;          // step 8: camera photosites; step 9: luminance moments
    private float _lastFocusUnits40 = 0.2f;         // step 8: autofocus distance read back from the GPU (units)
    private bool _comparePending40, _furnacePending40;

    // step 6: bakes the environment (CSEnvBake) when it changes, and turns the cells into cumulative tables when the
    // read-back arrives. Placeholder buffers stay bound until then (_EnvTable.z = 0: not used).
    private void EnsureEnvTable40(bool lit)
    {
        if (_envMarg40 == null)
        {
            _envMarg40 = new ComputeBuffer(EnvH40 + 1, sizeof(float));
            _envCond40 = new ComputeBuffer(EnvH40 * (EnvW40 + 1), sizeof(float));
            _envPdf40 = new ComputeBuffer(EnvW40 * EnvH40, sizeof(float));
        }
        string key = (environmentMap != null ? environmentMap.GetInstanceID().ToString() : "studio")
                     + (furnaceTest ? "|furnace" : "") + (lit ? "|lit" : "|dark") + (environmentSampling ? "|on" : "|off");
        if (key == _envKey40) return;
        _envKey40 = key;
        _envReady40 = false;
        _envGen40++;
        if (!environmentSampling) { environmentTableStatus = "off"; return; }
        if (!lit) { environmentTableStatus = "no environment light"; return; }
        if (_envBake40 == null)
        {
            _envBake40 = new RenderTexture(EnvW40, EnvH40, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
            _envBake40.Create();
        }
        int k = traceShader.FindKernel("CSEnvBake");
        traceShader.SetTexture(k, "_EnvMap", environmentMap != null ? (Texture)environmentMap : Texture2D.blackTexture);
        traceShader.SetTexture(k, "_EnvBakeDst", _envBake40);
        float mapW = environmentMap != null ? environmentMap.width : 1.0f;
        SetFloatAll("_EnvBakeLod", Mathf.Max(Mathf.Log(mapW / (4.0f * EnvW40), 2.0f), 0.0f));   // one bake point = one texel of this mip
        traceShader.Dispatch(k, (EnvW40 + 7) / 8, (EnvH40 + 7) / 8, 1);
        environmentTableStatus = "building";
        int gen = _envGen40;
        AsyncGPUReadback.Request(_envBake40, 0, TextureFormat.RFloat, req =>
        {
            if (gen != _envGen40 || _envPdf40 == null) return;   // a newer table was asked for, or the component was disabled
            if (req.hasError) { environmentTableStatus = "read-back failed"; return; }
            BuildEnvTable40(req.GetData<float>().ToArray());
        });
    }

    // step 6: cumulative tables of a piecewise-constant 2D density (rows, then the cells of each row), and the density of
    // each cell over the (u, v) square. Every cell keeps at least a thousandth of the average weight (no direction is
    // impossible).
    private void BuildEnvTable40(float[] w)
    {
        int W = EnvW40, H = EnvH40;
        if (w == null || w.Length < W * H) { environmentTableStatus = "bad read-back"; return; }
        double total = 0.0;
        for (int i = 0; i < W * H; i++)
        {
            if (!(w[i] > 0.0f) || float.IsInfinity(w[i])) w[i] = 0.0f;
            total += w[i];
        }
        if (!(total > 0.0)) { environmentTableStatus = "environment is black"; return; }
        float floorW = (float)(total / (W * H) * 1e-3);
        var cond = new float[H * (W + 1)];
        var marg = new float[H + 1];
        var pdf = new float[W * H];
        var rows = new double[H];
        double sum = 0.0;
        for (int y = 0; y < H; y++)
        {
            double rs = 0.0;
            for (int x = 0; x < W; x++) { w[y * W + x] += floorW; rs += w[y * W + x]; }
            rows[y] = rs;
            sum += rs;
            double acc = 0.0;
            for (int x = 0; x < W; x++) { acc += w[y * W + x]; cond[y * (W + 1) + x + 1] = (float)(acc / rs); }
            cond[y * (W + 1)] = 0.0f;
            cond[y * (W + 1) + W] = 1.0f;
        }
        double accR = 0.0;
        for (int y = 0; y < H; y++) { accR += rows[y]; marg[y + 1] = (float)(accR / sum); }
        marg[0] = 0.0f;
        marg[H] = 1.0f;
        for (int i = 0; i < W * H; i++) pdf[i] = (float)(w[i] / sum * W * H);
        _envMarg40.SetData(marg);
        _envCond40.SetData(cond);
        _envPdf40.SetData(pdf);
        _envReady40 = true;
        environmentTableStatus = "ready (" + W + " x " + H + ")";
    }

    // step 8: exposure and lens from the Unity Camera's Physical Camera settings. EV100 = log2(N^2 / t) - log2(ISO / 100)
    // with the working f-number N (1 + m), m = f / (d - f) the magnification at the focus distance (thin lens);
    // pixel value = luminance / (1.2 x 2^EV100) (saturation-based ISO speed, ISO 12232); luminance = value x Scene Nits.
    private void PhysicalCamera40(ref float exposureMul, ref float apertureR, ref float focusUnits, ref float iso)
    {
        physicalCameraResult = "";
        if (!physicalCamera) return;
        if (!_camera.usePhysicalProperties) { physicalCameraResult = "Turn on Physical Camera in the Camera component."; return; }
        float fMM = Mathf.Max(_camera.focalLength, 0.1f);
        float fN = Mathf.Max(_camera.aperture, 0.5f);
        float tSec = Mathf.Max(_camera.shutterSpeed, 1e-6f);
        iso = Mathf.Max(_camera.iso, 1.0f);
        if (!autoFocus) focusUnits = Mathf.Max(_camera.focusDistance, 1e-4f);
        float dMM = (autoFocus ? _lastFocusUnits40 : focusUnits) / MmToUnit;
        float mag = Mathf.Clamp(fMM / Mathf.Max(dMM - fMM, 1e-3f), 0.0f, 10.0f);
        float nEff = fN * (1.0f + mag);
        float ev100 = Mathf.Log(nEff * nEff / tSec, 2.0f) - Mathf.Log(iso / 100.0f, 2.0f);
        exposureMul = Mathf.Max(sceneNitsPerUnit, 1e-6f) / (1.2f * Mathf.Pow(2.0f, ev100)) * Mathf.Pow(2.0f, exposureEV);
        apertureR = depthOfField ? 0.5f * fMM / fN * MmToUnit : 0.0f;   // entrance pupil = focal length / f-number
        physicalCameraResult = string.Format("EV100 {0:0.00}   f/{1:0.0} (working f/{2:0.0} at magnification {3:0.00})   1/{4:0} s   ISO {5:0}",
            ev100, fN, nEff, mag, 1.0f / tSec, iso);
    }

    private void EnsureRaw40(int width, int height)
    {
        if (_raw40 != null && _raw40.width == width && _raw40.height == height) return;
        if (_raw40 != null) _raw40.Release();
        _raw40 = MakeRT(width, height, RenderTextureFormat.RFloat);
    }

    // step 10: in Linear color space an sRGB texture is sampled as linear values; the shader encodes it back
    private bool PhotoNeedsEncode40()
    {
        return referencePhoto != null && QualitySettings.activeColorSpace == ColorSpace.Linear
               && UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsSRGBFormat(referencePhoto.graphicsFormat);
    }

    [ContextMenu("Compare With Photo")]
    private void RequestCompare40()
    {
        if (!Application.isPlaying) { Debug.LogWarning("Compare With Photo works in Play mode."); return; }
        if (referencePhoto == null) { Debug.LogWarning("Set Reference Photo first (Validation)."); return; }
        _comparePending40 = true;
    }

    [ContextMenu("Measure Furnace Test")]
    private void RequestFurnace40()
    {
        if (!Application.isPlaying) { Debug.LogWarning("Measure Furnace Test works in Play mode."); return; }
        if (!furnaceTest) { Debug.LogWarning("Turn on Furnace Test first (Validation)."); return; }
        _furnacePending40 = true;
    }

    private static Color[] ReadRT40(RenderTexture rt)
    {
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply(false);
        RenderTexture.active = prev;
        Color[] px = tex.GetPixels();
        Destroy(tex);
        return px;
    }

    private static float SrgbToLinear40(float c)
    {
        return c <= 0.04045f ? c / 12.92f : Mathf.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    // step 10: mean SSIM of the luminance, 8 x 8 windows every 4 pixels (Wang et al. 2004; C1 = 0.01^2, C2 = 0.03^2)
    private static float Ssim40(float[] a, float[] b, int w, int h)
    {
        const double C1 = 0.0001, C2 = 0.0009;
        double total = 0.0;
        int count = 0;
        for (int y0 = 0; y0 + 8 <= h; y0 += 4)
            for (int x0 = 0; x0 + 8 <= w; x0 += 4)
            {
                double ma = 0.0, mb = 0.0, va = 0.0, vb = 0.0, cv = 0.0;
                for (int y = y0; y < y0 + 8; y++)
                    for (int x = x0; x < x0 + 8; x++)
                    {
                        double u = a[y * w + x], v = b[y * w + x];
                        ma += u; mb += v; va += u * u; vb += v * v; cv += u * v;
                    }
                ma /= 64.0; mb /= 64.0;
                va = va / 64.0 - ma * ma; vb = vb / 64.0 - mb * mb; cv = cv / 64.0 - ma * mb;
                total += ((2.0 * ma * mb + C1) * (2.0 * cv + C2)) / ((ma * ma + mb * mb + C1) * (va + vb + C2));
                count++;
            }
        return count > 0 ? (float)(total / count) : 0.0f;
    }

    // step 10: the render (without the comparison view) against the photo, both as display values at the picture size
    private void ComparePhoto40(int kernelFinal, int tgx, int tgy)
    {
        _comparePending40 = false;
        int w = _targetBuffer.width, h = _targetBuffer.height;
        var tmp = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
        tmp.Create();
        try
        {
            postShader.SetTexture(kernelFinal, "Result", tmp);
            SetFloatAll("_FurnaceView", 0.0f);
            SetVectorAll("_PhotoMode", new Vector4(0.0f, 0.0f, 1.0f, photoIsLinear ? 1.0f : 0.0f));
            postShader.Dispatch(kernelFinal, tgx, tgy, 1);
            Color[] r = ReadRT40(tmp);
            SetVectorAll("_PhotoMode", new Vector4(4.0f, 0.0f, 1.0f, photoIsLinear ? 1.0f : 0.0f));   // the photo alone
            postShader.Dispatch(kernelFinal, tgx, tgy, 1);
            Color[] p = ReadRT40(tmp);
            int n = r.Length;
            double sae = 0.0, sse = 0.0, lr0 = 0.0, lr1 = 0.0, lr2 = 0.0, lp0 = 0.0, lp1 = 0.0, lp2 = 0.0;
            var yr = new float[n];
            var yp = new float[n];
            for (int i = 0; i < n; i++)
            {
                Color a = r[i], b = p[i];
                float d0 = a.r - b.r, d1 = a.g - b.g, d2 = a.b - b.b;
                sae += Mathf.Abs(d0) + Mathf.Abs(d1) + Mathf.Abs(d2);
                sse += d0 * d0 + d1 * d1 + d2 * d2;
                lr0 += SrgbToLinear40(a.r); lr1 += SrgbToLinear40(a.g); lr2 += SrgbToLinear40(a.b);
                lp0 += SrgbToLinear40(b.r); lp1 += SrgbToLinear40(b.g); lp2 += SrgbToLinear40(b.b);
                yr[i] = 0.2126f * a.r + 0.7152f * a.g + 0.0722f * a.b;
                yp[i] = 0.2126f * b.r + 0.7152f * b.g + 0.0722f * b.b;
            }
            meanAbsError255 = (float)(sae / (3.0 * n) * 255.0);
            double mse = sse / (3.0 * n);
            psnrDb = mse > 1e-12 ? (float)(10.0 * System.Math.Log10(1.0 / mse)) : 99.0f;
            double lumR = 0.2126 * lr0 + 0.7152 * lr1 + 0.0722 * lr2, lumP = 0.2126 * lp0 + 0.7152 * lp1 + 0.0722 * lp2;
            suggestedExposureEV = lumR > 0.0 && lumP > 0.0 ? (float)System.Math.Log(lumP / lumR, 2.0) : 0.0f;
            double g0 = lp0 / System.Math.Max(lr0, 1e-9), g1 = lp1 / System.Math.Max(lr1, 1e-9), g2 = lp2 / System.Math.Max(lr2, 1e-9);
            suggestedWhiteGain = new Vector3((float)(g0 / System.Math.Max(g1, 1e-9)), 1.0f, (float)(g2 / System.Math.Max(g1, 1e-9)));
            ssim = Ssim40(yr, yp, w, h);
            regionComparison = CompareRegions41(r, p, w, h);   // 41_0
            photoComparison = string.Format("{0} x {1} px, {2} samples: mean abs error {3:0.0}/255, PSNR {4:0.0} dB, SSIM {5:0.000}, exposure {6:+0.00;-0.00} EV, white gain R {7:0.000} B {8:0.000}",
                w, h, samplesAccumulated, meanAbsError255, psnrDb, ssim, suggestedExposureEV, suggestedWhiteGain.x, suggestedWhiteGain.z);
            Debug.Log("Compare With Photo: " + photoComparison + "\nRegions: " + regionComparison);
        }
        catch (System.Exception ex)
        {
            photoComparison = "Compare failed: " + ex.Message;
            Debug.LogError(photoComparison);
        }
        finally
        {
            postShader.SetTexture(kernelFinal, "Result", _targetBuffer);
            tmp.Release();
        }
    }

    // step 10: mean, min and max of the white-furnace picture (linear values; 1 everywhere when energy is conserved)
    private void MeasureFurnace40(RenderTexture src)
    {
        _furnacePending40 = false;
        Color[] px = ReadRT40(src);
        double total = 0.0;
        float mn = float.MaxValue, mx = float.MinValue;
        int near = 0;
        foreach (Color c in px)
        {
            float y = 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
            total += y;
            mn = Mathf.Min(mn, y);
            mx = Mathf.Max(mx, y);
            if (Mathf.Abs(y - 1.0f) <= 0.02f) near++;
        }
        furnaceResult = string.Format("mean {0:0.0000}, min {1:0.000}, max {2:0.000}, {3:0.0} % of pixels within 2 % of 1 ({4} samples{5})",
            total / px.Length, mn, mx, 100.0 * near / px.Length, samplesAccumulated, denoise ? ", denoiser on" : "");
        Debug.Log("Furnace test: " + furnaceResult);
    }

    // ---- 41_0 helpers: measured spectra, camera response, region comparison ----
    private ComputeBuffer _specTables41;
    private readonly float[] _specData41 = new float[6 * 81];   // 0 paper, 1 ink, 2 case, 3-5 camera R, G, B at 380-780 nm, 5 nm
    private Matrix4x4 _camCcm41 = Matrix4x4.identity;
    private bool _camCcmOk41;

    // A curve through (wavelength, value) pairs; tangents along the neighbouring chords (no overshoot past the points)
    private static AnimationCurve Curve41(params float[] xy)
    {
        int n = xy.Length / 2;
        var keys = new Keyframe[n];
        for (int i = 0; i < n; i++)
        {
            int a = Mathf.Max(i - 1, 0), b = Mathf.Min(i + 1, n - 1);
            float t = b > a ? (xy[2 * b + 1] - xy[2 * a + 1]) / (xy[2 * b] - xy[2 * a]) : 0.0f;
            keys[i] = new Keyframe(xy[2 * i], xy[2 * i + 1], t, t);
        }
        return new AnimationCurve(keys);
    }

    private static float CurveAt41(AnimationCurve c, float lam, float hi)
    {
        if (c == null || c.length == 0) return 0.0f;
        return Mathf.Clamp(c.Evaluate(lam), 0.0f, hi);
    }

    // The 6 curves at 380-780 nm in 5 nm steps (the shader interpolates linearly between them) and the camera's color
    // matrix. Rebuilt every frame (486 values): inspector edits show at once.
    private void EnsureSpecTables41()
    {
        if (_specTables41 == null) _specTables41 = new ComputeBuffer(6 * 81, sizeof(float));
        AnimationCurve[] cs = { paperReflectanceCurve, inkReflectanceCurve, caseReflectanceCurve, cameraRedCurve, cameraGreenCurve, cameraBlueCurve };
        for (int t = 0; t < 6; t++)
            for (int i = 0; i < 81; i++)
                _specData41[t * 81 + i] = CurveAt41(cs[t], 380.0f + 5.0f * i, t < 3 ? 1.0f : 1e6f);
        FitCameraMatrix41();
        _specTables41.SetData(_specData41);
    }

    // The same linear interpolation as SpecTab41 in the shader
    private double TableAt41(int t, double lam)
    {
        double f = System.Math.Min(System.Math.Max((lam - 380.0) / 5.0, 0.0), 80.0);
        int i = System.Math.Min((int)f, 79);
        return _specData41[t * 81 + i] + (_specData41[t * 81 + i + 1] - _specData41[t * 81 + i]) * (f - i);
    }

    // Camera raw RGB of the renderer's 3 basis spectra under the white light (K, summed over 380-780 nm in 1 nm steps as
    // the shader's estimate converges to); the curves are scaled so the white light gives raw green = 1. The color matrix
    // is inverse(K x RgbToCoef): every plain RGB color comes back as itself (white stays white), while measured spectra
    // show the camera's own color differences.
    private void FitCameraMatrix41()
    {
        _camCcmOk41 = false;
        var K = new double[3, 3];
        double wr = 0.0, wg = 0.0, wb = 0.0;
        for (int i = 0; i < 400; i++)
        {
            double l = 380.0 + i + 0.5;
            Vector3 b = Basis38(l);
            double W = WhiteAt38(l);
            double sr = TableAt41(3, l), sg = TableAt41(4, l), sb = TableAt41(5, l);
            for (int j = 0; j < 3; j++) { K[0, j] += sr * W * b[j]; K[1, j] += sg * W * b[j]; K[2, j] += sb * W * b[j]; }
            wr += sr * W; wg += sg * W; wb += sb * W;
        }
        if (!(wg > 1e-12)) { cameraResponseResult = "The green curve is zero."; return; }
        double sc = 1.0 / wg;
        for (int t = 3; t < 6; t++)
            for (int i = 0; i < 81; i++) _specData41[t * 81 + i] = (float)(_specData41[t * 81 + i] * sc);
        var KM = new double[3, 3];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                KM[r, c] = sc * (K[r, 0] * _rgbToCoef38[0, c] + K[r, 1] * _rgbToCoef38[1, c] + K[r, 2] * _rgbToCoef38[2, c]);
        double det = KM[0, 0] * (KM[1, 1] * KM[2, 2] - KM[1, 2] * KM[2, 1]) - KM[0, 1] * (KM[1, 0] * KM[2, 2] - KM[1, 2] * KM[2, 0])
                   + KM[0, 2] * (KM[1, 0] * KM[2, 1] - KM[1, 1] * KM[2, 0]);
        if (!(System.Math.Abs(det) > 1e-9)) { cameraResponseResult = "The three curves are too alike: no color matrix."; return; }
        double[,] Ci = Invert3x3_38(KM);
        var M = Matrix4x4.identity;
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                if (double.IsNaN(Ci[r, c]) || double.IsInfinity(Ci[r, c])) { cameraResponseResult = "Color matrix failed."; return; }
                M[r, c] = (float)Ci[r, c];
            }
        _camCcm41 = M;
        _camCcmOk41 = true;
        cameraResponseResult = string.Format("white light -> raw R {0:0.000}, G 1, B {1:0.000}; color matrix ({2:0.00} {3:0.00} {4:0.00} / {5:0.00} {6:0.00} {7:0.00} / {8:0.00} {9:0.00} {10:0.00})",
            wr * sc, wb * sc, Ci[0, 0], Ci[0, 1], Ci[0, 2], Ci[1, 0], Ci[1, 1], Ci[1, 2], Ci[2, 0], Ci[2, 1], Ci[2, 2]);
    }

    // ---- 43_0: HDNS-2100 lens part (main view and focus only) ----
    private readonly Vector4[] _lp43Planes = new Vector4[5];

    // ---- 45_0: lens A (blueprint concept A): the HDNS-2100 housing without its flange, a light pipe that is solid down to
    // the light exit, and a molded lens plate around the lens. Uses the _LP43 lens uniforms plus _LPA45 and _LPB45. ----
    private void UpdateLensA45(float surfaceRefY, Vector2 mousePos, float lensY)
    {
        bool on = showLensPart && realGeometry;
        float U = MmToUnit;
        SetVectorAll("_LP43a", new Vector4(on ? 1.0f : 0.0f, 0.0f, 0.0f, 0.0f));
        if (!on) return;
        float sg = lensPartPipeTowardPlusZ ? 1.0f : -1.0f;
        float yR = surfaceRefY + lensReferencePlaneMM;
        float yT = yR + Mathf.Max(lensPartHousingHeightMM, 0.1f);
        float hv = Mathf.Max(lensPartTopWidthMM, 0.1f) * 0.5f, hu = Mathf.Max(lensPartTopLengthMM, 0.1f) * 0.5f;
        float slope = Mathf.Max(lensPartSideSlope, 0.0f);
        float wall = Mathf.Clamp(lensPartWallMM, 0.05f, 0.45f * Mathf.Min(hv, hu));
        float ax = mousePos.x, az = mousePos.y;
        float pipeTop = yR + Mathf.Max(lensPartPipeTopMM, lensPartHousingHeightMM);
        float reach = Mathf.Max(lensPartPipeReachMM, hu + 0.5f);
        float topRun = (pipeTop - yT) * Mathf.Max(slope, 0.3f);
        float zm = Mathf.Min(hu + topRun, reach - 0.1f);
        float foot = reach + (pipeTop - yR) * 0.33f;   // the LED face leans out to the reference plane, as in 43_0

        // light pipe outline in (distance along the pipe, height), clockwise: mirror face, top, LED face, underside
        Vector2[] poly = { new Vector2(hu, yT), new Vector2(zm, pipeTop), new Vector2(reach, pipeTop), new Vector2(foot, yR) };
        for (int i = 0; i < 4; i++)
        {
            Vector2 p0 = poly[i], p1 = poly[(i + 1) % 4];
            Vector2 e = p1 - p0;
            Vector2 n = new Vector2(-e.y, e.x).normalized;   // outward for a clockwise outline
            Vector3 nW = new Vector3(0.0f, n.y, n.x * sg);
            Vector3 pW = new Vector3(ax, p0.y, az + sg * p0.x) * U;
            _lp43Planes[i] = new Vector4(nW.x, nW.y, nW.z, Vector3.Dot(nW, pW));
        }
        _lp43Planes[4] = Vector4.zero;   // unused face: a zero normal changes nothing

        float hp = Mathf.Max(lensPartPipeWidthMM, 0.1f) * 0.5f;
        float ex1 = Mathf.Max(lensPartExitOuterMM, 0.1f);
        float ex0 = Mathf.Max(ex1 - Mathf.Max(lensPartExitLengthMM, 0.05f), 0.0f);
        float ez0 = az + sg * ex0, ez1 = az + sg * ex1;
        float exitBottom = yR - Mathf.Max(lensPartExitBelowMM, 0.0f);
        float rL = Mathf.Max(lensDiameterMM, 0.01f) * 0.5f;   // lens rim radius = the plate's hole
        float m0 = lensY - 0.30f, m1 = lensY + 0.30f;         // plate 0.60 thick, centered on the lens
        float cut = yT - wall - m1;
        float qx = (hv - wall) + cut * slope - 0.10f;         // half widths kept 0.10 inside the cavity
        float qz = (hu - wall) + cut * slope - 0.10f;
        float xext = hv + slope * (yT - yR), zext = Mathf.Max(hu + slope * (yT - yR), foot);

        SetTF42("_LP43a", new Vector4(1.0f, yR * U, (yR + Mathf.Max(lensPartFlangeThicknessMM, 0.0f)) * U, yT * U));
        SetTF42("_LP43b", new Vector4(ax * U, az * U, az * U, 0.0f));
        SetTF42("_LP43c", new Vector4(0.0f, hv * U, hu * U, slope));
        SetTF42("_LP43d", new Vector4(wall * U, Mathf.Max(lensPartBossHoleMM, 0.1f) * 0.5f * U, hp * U, exitBottom * U));
        SetTF42("_LP43e", new Vector4(Mathf.Min(ez0, ez1) * U, Mathf.Max(ez0, ez1) * U, pipeTop * U, 0.0f));
        SetTF42("_LPA45", new Vector4(m0 * U, m1 * U, rL * U, qx * U));
        SetTF42("_LPB45", new Vector4(qz * U, 0.0f, 0.0f, 0.0f));
        SetTF42("_LP43Box0", new Vector4(ax - xext, exitBottom - 0.01f, az - zext, 0.0f) * U);
        SetTF42("_LP43Box1", new Vector4(ax + xext, pipeTop + 0.01f, az + zext, 0.0f) * U);
        traceShader.SetVectorArray("_LP43P", _lp43Planes);
        focusShader.SetVectorArray("_LP43P", _lp43Planes);
    }

    // ---- 42_0: sensor package from the datasheets (main view and focus only) ----
    private void SetTF42(string name, Vector4 v) { traceShader.SetVector(name, v); focusShader.SetVector(name, v); }
    private void SetTF42(string name, float v) { traceShader.SetFloat(name, v); focusShader.SetFloat(name, v); }

    private void UpdatePackage42(float surfaceRefY, float sensorY, Vector2 mousePos)
    {
        bool on = datasheetPackage && realGeometry;
        float U = MmToUnit;
        Vector3 body = new Vector3(Mathf.Max(packageBodyMM.x, 0.1f), Mathf.Max(packageBodyMM.y, 0.1f), Mathf.Max(packageBodyMM.z, 0.1f));
        float lidY = surfaceRefY + packageLidHeightMM;
        float topY = lidY + body.y;
        float bossH = Mathf.Max(packageBossHeightMM, 0.0f);
        float bossBottomY = lidY - bossH;
        float holeR = Mathf.Max(packageClearPathMM, 0.01f) * 0.5f;
        Vector2 ap = mousePos;   // the aperture sits on the lens axis
        Vector2 apOff = new Vector2(packageApertureFromEdgeMM.x - body.x * 0.5f, packageApertureFromEdgeMM.y - body.z * 0.5f);
        Vector2 bc = ap - apOff;   // body center
        float t = Mathf.Max(packagePinThicknessMM, 0.01f);
        float shoulderY = topY - Mathf.Max(packagePinShoulderBelowTopMM, 0.0f) - 0.5f * t;
        float tipY = shoulderY - Mathf.Max(packagePinLengthMM, 0.0f);
        float halfSpan = Mathf.Max(packagePinSpanMM * 0.5f, body.x * 0.5f + t);
        float rnd = Mathf.Min(Mathf.Max(packageEdgeRoundMM, 0.0f), 0.45f * Mathf.Min(body.x, Mathf.Min(body.y, body.z)));
        SetVectorAll("_Pkg42", new Vector4(on ? 1.0f : 0.0f, lidY * U, topY * U, rnd * U));
        if (!on) { packageStatus = datasheetPackage ? "Needs Real Geometry on." : "off"; return; }
        SetTF42("_PkgBody42", new Vector4(bc.x * U, body.x * 0.5f * U, bc.y * U, body.z * 0.5f * U));
        SetTF42("_PkgBoss42", new Vector4(ap.x * U, bossBottomY * U, ap.y * U, Mathf.Max(packageBossDiameterMM, 2.0f * holeR) * 0.5f * U));
        SetTF42("_PkgHole42", new Vector4(holeR * U, sensorY * U, 0.0f, 0.0f));
        SetTF42("_PkgPin42", new Vector4(Mathf.Max(packagePinWidthMM, 0.01f), t, Mathf.Max(packagePinShoulderWidthMM, 0.01f), packagePinStaggerMM) * U);
        SetTF42("_PkgPin42b", new Vector4(shoulderY, tipY, halfSpan, Mathf.Max(packagePinPitchMM, 0.1f)) * U);
        // the case shading zones (marking on the top, gold ring around the aperture) follow the package
        SetTF42("_HousingCenter", new Vector4(bc.x * U, bossBottomY * U, bc.y * U, 0.0f));
        SetTF42("_HousingSize", new Vector4(body.x * 0.5f * U, (topY - bossBottomY) * U, body.z * 0.5f * U, 0.0f));
        SetTF42("_HousingFloor", Mathf.Max(bossH, 0.005f) * U);
        SetTF42("_HousingWallBottom", bossBottomY * U);
        SetTF42("_PinholeRadius", holeR * U);
        SetTF42("_PinPlace", new Vector4(shoulderY * U, Mathf.Max(packagePinPitchMM, 0.1f) * U, topY * U, 0.0f));
        SetTF42("_CaseBevel", rnd * U);

        float dieInBody = sensorY - surfaceRefY - packageLidHeightMM;
        float lensTop = surfaceToLensMM + centerThicknessMM * 0.5f;
        packageStatus = string.Format("die {0:0.000} mm above the paper = {1:0.000} mm above the lid ({2}); lens top {3:0.000} mm, boss bottom {4:0.000} mm ({5}); body top {6:0.000} mm, lead tips {7:0.000} mm",
            sensorY - surfaceRefY, dieInBody, dieInBody > 0.0f && dieInBody < body.y ? "inside the body" : "NOT inside the body",
            lensTop, packageLidHeightMM - bossH, lensTop < packageLidHeightMM - bossH ? "clear" : "the lens runs into the boss",
            packageLidHeightMM + body.y, tipY - surfaceRefY);
    }

    // ---- 41_0: die films ----
    private Texture3D _filmLut41;
    private string _filmKey41;
    private const int FilmNc41 = 64, FilmNl41 = 201, FilmNs41 = 24;   // angle cosine, wavelength (2 nm), thickness factor
    private static readonly double[] SiN41 = { 5.900, 5.570, 5.214, 4.858, 4.604, 4.452, 4.300, 4.212, 4.124, 4.054, 4.002,
                                               3.950, 3.910, 3.870, 3.836, 3.808, 3.780, 3.760, 3.740, 3.720, 3.700 };
    private static readonly double[] SiK41 = { 0.7500, 0.3870, 0.2830, 0.1790, 0.1156, 0.0928, 0.0700, 0.0580, 0.0460, 0.0370, 0.0310,
                                               0.0250, 0.0214, 0.0178, 0.0150, 0.0130, 0.0110, 0.0098, 0.0086, 0.0076, 0.0068 };

    // The die-film reflectance table read by the shader (FilmAt41): rebuilt only when the film settings change
    private void EnsureFilmLut41()
    {
        float z = Mathf.Clamp(dieFilmVariation, 0.0f, 0.5f);
        float dOx = Mathf.Max(dieOxideNM, 0.0f), dNi = Mathf.Max(dieNitrideNM, 0.0f);
        string key = dOx + "|" + dNi + "|" + z;
        if (_filmLut41 != null && key == _filmKey41) return;
        _filmKey41 = key;
        if (_filmLut41 == null)
            _filmLut41 = new Texture3D(FilmNc41, FilmNl41, FilmNs41, TextureFormat.RFloat, false)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        var data = new float[FilmNc41 * FilmNl41 * FilmNs41];
        for (int k = 0; k < FilmNs41; k++)
        {
            double sc = 1.0 - z + 2.0 * z * k / (FilmNs41 - 1);
            for (int j = 0; j < FilmNl41; j++)
                for (int i = 0; i < FilmNc41; i++)
                    data[i + FilmNc41 * (j + FilmNl41 * k)] = (float)FilmR41(i / (double)(FilmNc41 - 1), 380.0 + 2.0 * j, 1.0, dOx * sc, dNi * sc);
        }
        _filmLut41.SetPixelData(data, 0);
        _filmLut41.Apply(false);
    }

    // Reflectance of silicon under silicon nitride (top, dNi nm) over silicon dioxide (dOx nm), unpolarized, for light at
    // cosine c in a medium of index n0, wavelength lam (nm). Each face reflects with its Fresnel amplitude; the waves bounced
    // inside the films add up with their phase (Airy summation from the bottom up). Admittances: N cos(theta) for s,
    // N / cos(theta) for p; r = (eta_a - eta_b) / (eta_a + eta_b); silicon N = n + ik, phase exp(+i 2 beta).
    // Indices: silicon nitride 2.000 + 0.0130 / lambda^2, silicon dioxide (Malitson) 1.4485 + 0.00354 / lambda^2 (lambda in um),
    // silicon n, k as in the shader (Green 2008 / Aspnes & Studna 1983).
    private static double FilmR41(double c, double lam, double n0, double dOx, double dNi)
    {
        double lu = lam * 1e-3;
        double n1 = 2.000 + 0.0130 / (lu * lu), n2 = 1.4485 + 0.00354 / (lu * lu);
        double f = System.Math.Min(System.Math.Max((lam - 380.0) / 20.0, 0.0), 20.0);
        int ii = System.Math.Min((int)f, 19);
        double ft = f - ii;
        var Ns = new System.Numerics.Complex(SiN41[ii] + (SiN41[ii + 1] - SiN41[ii]) * ft, SiK41[ii] + (SiK41[ii + 1] - SiK41[ii]) * ft);
        double c0 = System.Math.Max(c, 1e-4);
        double s0 = n0 * System.Math.Sqrt(System.Math.Max(1.0 - c0 * c0, 0.0));
        double c1 = System.Math.Sqrt(System.Math.Max(1.0 - (s0 / n1) * (s0 / n1), 0.0));
        double c2 = System.Math.Sqrt(System.Math.Max(1.0 - (s0 / n2) * (s0 / n2), 0.0));
        System.Numerics.Complex q = s0 / Ns;
        System.Numerics.Complex cs = System.Numerics.Complex.Sqrt(1.0 - q * q);
        double b1 = 4.0 * System.Math.PI * n1 * dNi * c1 / lam, b2 = 4.0 * System.Math.PI * n2 * dOx * c2 / lam;
        var e1 = new System.Numerics.Complex(System.Math.Cos(b1), System.Math.Sin(b1));
        var e2 = new System.Numerics.Complex(System.Math.Cos(b2), System.Math.Sin(b2));
        double R = 0.0;
        for (int pol = 0; pol < 2; pol++)
        {
            bool sp = pol == 0;
            double h0 = sp ? n0 * c0 : n0 / c0;
            double h1 = sp ? n1 * c1 : n1 / System.Math.Max(c1, 1e-4);
            double h2 = sp ? n2 * c2 : n2 / System.Math.Max(c2, 1e-4);
            System.Numerics.Complex hs = sp ? Ns * cs : Ns / cs;
            System.Numerics.Complex r2s = (h2 - hs) / (h2 + hs);
            double r12 = (h1 - h2) / (h1 + h2), r01 = (h0 - h1) / (h0 + h1);
            System.Numerics.Complex G2 = (r12 + r2s * e2) / (1.0 + r12 * r2s * e2);
            System.Numerics.Complex G1 = (r01 + G2 * e1) / (1.0 + r01 * G2 * e1);
            R += G1.Magnitude * G1.Magnitude;
        }
        return System.Math.Min(System.Math.Max(0.5 * R, 0.0), 1.0);
    }

    // Linear sRGB -> CIELAB (D65 white)
    private static Vector3 LabOfLinear41(double r, double g, double b)
    {
        double X = 0.4124564 * r + 0.3575761 * g + 0.1804375 * b;
        double Y = 0.2126729 * r + 0.7151522 * g + 0.0721750 * b;
        double Z = 0.0193339 * r + 0.1191920 * g + 0.9503041 * b;
        double fx = LabF41(X / 0.95047), fy = LabF41(Y), fz = LabF41(Z / 1.08883);
        return new Vector3((float)(116.0 * fy - 16.0), (float)(500.0 * (fx - fy)), (float)(200.0 * (fy - fz)));
    }

    private static double LabF41(double t)
    {
        const double d = 6.0 / 29.0;
        return t > d * d * d ? System.Math.Pow(t, 1.0 / 3.0) : t / (3.0 * d * d) + 4.0 / 29.0;
    }

    private static double Rad41(double deg) { return deg * System.Math.PI / 180.0; }

    private static double Hue41(double b, double ap)
    {
        if (b == 0.0 && ap == 0.0) return 0.0;
        double h = System.Math.Atan2(b, ap) * 180.0 / System.Math.PI;
        return h < 0.0 ? h + 360.0 : h;
    }

    // CIEDE2000 color difference (Sharma, Wu, Dalal 2005), kL = kC = kH = 1
    private static double DeltaE2000_41(Vector3 lab1, Vector3 lab2)
    {
        double L1 = lab1.x, a1 = lab1.y, b1 = lab1.z, L2 = lab2.x, a2 = lab2.y, b2 = lab2.z;
        const double P25 = 6103515625.0;   // 25^7
        double C1 = System.Math.Sqrt(a1 * a1 + b1 * b1), C2 = System.Math.Sqrt(a2 * a2 + b2 * b2);
        double Cb7 = System.Math.Pow(0.5 * (C1 + C2), 7.0);
        double G = 0.5 * (1.0 - System.Math.Sqrt(Cb7 / (Cb7 + P25)));
        double a1p = (1.0 + G) * a1, a2p = (1.0 + G) * a2;
        double C1p = System.Math.Sqrt(a1p * a1p + b1 * b1), C2p = System.Math.Sqrt(a2p * a2p + b2 * b2);
        double h1p = Hue41(b1, a1p), h2p = Hue41(b2, a2p);
        double dLp = L2 - L1, dCp = C2p - C1p;
        double dhp = 0.0;
        if (C1p * C2p != 0.0)
        {
            dhp = h2p - h1p;
            if (dhp > 180.0) dhp -= 360.0;
            else if (dhp < -180.0) dhp += 360.0;
        }
        double dHp = 2.0 * System.Math.Sqrt(C1p * C2p) * System.Math.Sin(Rad41(0.5 * dhp));
        double Lbp = 0.5 * (L1 + L2), Cbp = 0.5 * (C1p + C2p);
        double hbp;
        if (C1p * C2p == 0.0) hbp = h1p + h2p;
        else if (System.Math.Abs(h1p - h2p) <= 180.0) hbp = 0.5 * (h1p + h2p);
        else if (h1p + h2p < 360.0) hbp = 0.5 * (h1p + h2p + 360.0);
        else hbp = 0.5 * (h1p + h2p - 360.0);
        double T = 1.0 - 0.17 * System.Math.Cos(Rad41(hbp - 30.0)) + 0.24 * System.Math.Cos(Rad41(2.0 * hbp))
                 + 0.32 * System.Math.Cos(Rad41(3.0 * hbp + 6.0)) - 0.20 * System.Math.Cos(Rad41(4.0 * hbp - 63.0));
        double dTheta = 30.0 * System.Math.Exp(-((hbp - 275.0) / 25.0) * ((hbp - 275.0) / 25.0));
        double Cbp7 = System.Math.Pow(Cbp, 7.0);
        double RC = 2.0 * System.Math.Sqrt(Cbp7 / (Cbp7 + P25));
        double SL = 1.0 + 0.015 * (Lbp - 50.0) * (Lbp - 50.0) / System.Math.Sqrt(20.0 + (Lbp - 50.0) * (Lbp - 50.0));
        double SC = 1.0 + 0.045 * Cbp;
        double SH = 1.0 + 0.015 * Cbp * T;
        double RT = -System.Math.Sin(Rad41(2.0 * dTheta)) * RC;
        double tl = dLp / SL, tc = dCp / SC, th = dHp / SH;
        return System.Math.Sqrt(tl * tl + tc * tc + th * th + RT * tc * th);
    }

    // Per region: mean color of render and photo (averaged as linear light), CIEDE2000 between them, L*, brightness ratio
    private string CompareRegions41(Color[] r, Color[] p, int w, int h)
    {
        if (compareRegions == null || compareRegions.Length == 0) return "no regions set";
        var sb = new System.Text.StringBuilder();
        double sumDe = 0.0, maxDe = 0.0;
        int nReg = 0;
        foreach (CompareRegion reg in compareRegions)
        {
            if (reg == null) continue;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(reg.area.xMin * w), 0, w - 1), x1 = Mathf.Clamp(Mathf.CeilToInt(reg.area.xMax * w), x0 + 1, w);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(reg.area.yMin * h), 0, h - 1), y1 = Mathf.Clamp(Mathf.CeilToInt(reg.area.yMax * h), y0 + 1, h);
            double r0 = 0.0, r1 = 0.0, r2 = 0.0, p0 = 0.0, p1 = 0.0, p2 = 0.0;
            int cnt = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    Color a = r[y * w + x], b = p[y * w + x];
                    r0 += SrgbToLinear40(a.r); r1 += SrgbToLinear40(a.g); r2 += SrgbToLinear40(a.b);
                    p0 += SrgbToLinear40(b.r); p1 += SrgbToLinear40(b.g); p2 += SrgbToLinear40(b.b);
                    cnt++;
                }
            r0 /= cnt; r1 /= cnt; r2 /= cnt; p0 /= cnt; p1 /= cnt; p2 /= cnt;
            Vector3 labR = LabOfLinear41(r0, r1, r2), labP = LabOfLinear41(p0, p1, p2);
            double de = DeltaE2000_41(labR, labP);
            double yR = 0.2126 * r0 + 0.7152 * r1 + 0.0722 * r2, yP = 0.2126 * p0 + 0.7152 * p1 + 0.0722 * p2;
            sb.AppendFormat("{0}: dE00 {1:0.0} (L* {2:0.0} render / {3:0.0} photo, photo/render brightness {4:0.00});  ",
                reg.name, de, labR.x, labP.x, yP / System.Math.Max(yR, 1e-9));
            sumDe += de;
            maxDe = System.Math.Max(maxDe, de);
            nReg++;
        }
        return string.Format("mean dE00 {0:0.0}, largest {1:0.0}, {2} regions:  ", sumDe / System.Math.Max(nReg, 1), maxDe, nReg) + sb.ToString();
    }

    // Outlines of the comparison regions over the Game view (while a reference photo is set)
    private void DrawRegions41()
    {
        if (!showCompareRegions || referencePhoto == null || compareRegions == null) return;
        float W = Screen.width, H = Screen.height;
        Color prev = GUI.color;
        GUI.color = Color.yellow;
        foreach (CompareRegion reg in compareRegions)
        {
            if (reg == null) continue;
            var rc = new Rect(reg.area.xMin * W, (1.0f - reg.area.yMax) * H, reg.area.width * W, reg.area.height * H);
            GUI.DrawTexture(new Rect(rc.xMin, rc.yMin, rc.width, 1.0f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rc.xMin, rc.yMax - 1.0f, rc.width, 1.0f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rc.xMin, rc.yMin, 1.0f, rc.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rc.xMax - 1.0f, rc.yMin, 1.0f, rc.height), Texture2D.whiteTexture);
            GUI.Label(new Rect(rc.xMin + 3.0f, rc.yMin + 2.0f, 300.0f, 20.0f), reg.name);
        }
        GUI.color = prev;
    }

    private void OnDisable()
    {
        if (_bloomA != null) { _bloomA.Release(); _bloomA = null; }   // 34_0
        if (_focusBuf != null) { _focusBuf.Release(); _focusBuf = null; }
        if (_ggxLut38 != null) { _ggxLut38.Release(); _ggxLut38 = null; }   // 38_0
        if (_paperSlope38 != null) { DestroyImmediate(_paperSlope38); _paperSlope38 = null; _paperSlopeSrc38 = null; }
        if (_guideN != null) { _guideN.Release(); _guideN = null; }   // 35_0
        if (_guideA != null) { _guideA.Release(); _guideA = null; }
        if (_dnA != null) { _dnA.Release(); _dnA = null; }
        if (_dnB != null) { _dnB.Release(); _dnB = null; }
        if (_guideM != null) { _guideM.Release(); _guideM = null; }   // 40_0
        if (_raw40 != null) { _raw40.Release(); _raw40 = null; }
        if (_envBake40 != null) { _envBake40.Release(); _envBake40 = null; }
        if (_envMarg40 != null) { _envMarg40.Release(); _envMarg40 = null; }
        if (_envCond40 != null) { _envCond40.Release(); _envCond40 = null; }
        if (_envPdf40 != null) { _envPdf40.Release(); _envPdf40 = null; }
        if (_specTables41 != null) { _specTables41.Release(); _specTables41 = null; }   // 41_0
        if (_filmLut41 != null) { DestroyImmediate(_filmLut41); _filmLut41 = null; _filmKey41 = null; }
        _envKey40 = null; _envReady40 = false; _envGen40++;
        if (_bloomB != null) { _bloomB.Release(); _bloomB = null; }
        if (_caseMarkTex != null) { Destroy(_caseMarkTex); _caseMarkTex = null; _markKey = null; }
        if (_targetBuffer != null) _targetBuffer.Release();
        if (_accumulationBuffer != null) _accumulationBuffer.Release();
        if (_sensorImage != null) _sensorImage.Release();
        if (_defaultSurface != null) { Destroy(_defaultSurface); _defaultSurface = null; }
        if (_markTex != null) { DestroyImmediate(_markTex); _markTex = null; }
        _marksDirty = true;
    }
}