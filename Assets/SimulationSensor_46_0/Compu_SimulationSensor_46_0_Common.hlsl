// 46_0: the LED body follows the light pipe face (_LedBodyWin, _LedBodyAim, _LedBodyAxisW).
// _LightPosition and _LedAim are the light at the pipe exit.
// Compu_SimulationSensor_46_0_Common.hlsl
// 45_0: lens A (blueprint concept A): the lens part has no flange, see IntersectLensA45.
// 43_0: + the HDNS-2100 lens part (IntersectLensPart43), main view and focus only.
// 42_0: code shared by the kernel files - 41_0 plus the datasheet sensor package (IntersectPackage42, IntersectPins42),
// used by the main view (Trace) and the focus pick (Focus) only. The sensor kernels do not call it.
// Included at the top of every kernel file: Trace, Sensor, Post, Focus, Denoise.
// Code that only one kernel file uses is kept in that file.

// 38_0 (beauty renderer, physical materials steps 3-5): chip housing - EDM mold texture from its VDI 3400 grade (slopes
//       drawn above the pixel size, slope variance -> roughness below it), exposed silica filler grains, engraved laser
//       marking, gold (Johnson & Christy) and silicon optical constants; LED - the epoxy is a real clear volume
//       (refraction, total internal reflection, absorption), the floor (ceramic, gold pads, die) is lit through it, the
//       die glows from the LED's own output, Gaussian LED spectrum; paper - cellulose gloss layer over the matte body
//       (measured total reflectance kept), fiber slopes filtered over the pixel (LEAN), light spread in the main view
//       (30_0 model), glossier ink, optical brighteners (spectral). Main view only: the sensor kernels are unchanged.
// 38_0 (beauty renderer, physical light steps 1 + 2): energy-correct reflection (height-correlated Smith G2, F90,
//       Kulla-Conty multiple scattering, diffuse coupled to the gloss layer, visible-normal sampling) and spectral light
//       transport (3 wavelengths per path, smooth RGB -> spectrum basis, blackbody white, CIE 1931 fit, Cauchy dispersion
//       in the clear parts). Both can be switched off in C#. Main view only: the sensor kernels are unchanged.
// 37_0 (beauty renderer): the movable light can be a SPOT (a lamp lens that sends light only inside a cone with a soft
//       edge; soft shadows from the lens size), DIRECTIONAL (parallel light from one direction, like the sun) or the
//       36_0 glowing ball. 'Spotlight Only' (set in C#) turns the environment and studio lights off. Main view only.
// 36_0 (beauty renderer): a movable light - a small glowing ball that lights the main view (soft shadows, shows in
//       reflections, sampled directly with shadow rays and weighted against bounce rays). Main view only.
// 35_0 (beauty renderer, phase 7): denoiser (edge-aware, guided by the first-hit normal, depth and base color),
//       fast preview while moving (2 x 2 or 4 x 4 pixel blocks), first-hit guide pictures. Main view only.
// 34_0 (beauty renderer, phases 5 + 6): real rounded geometry (case shell, LED body, pins), real marking text on the
//       case top, optional circuit board above the chip; camera with a real aperture (depth of field, autofocus),
//       bloom, vignette and chromatic aberration. Main view only: the sensor kernels are unchanged.
// 33_0 (beauty renderer, phases 1-4): the main view is a new path tracer with physical materials, studio lights,
//       an environment and a tone curve (see the 33_0 block at the end of this file).
//       The sensor kernels and all hit tests are the 32_0 code, unchanged. Drawing only.
// 32_0 (main view looks): the LED is drawn like a real 1206 chip LED: white substrate base with gold end terminals and
//       a green polarity mark, water-clear epoxy top (view ray bent at the epoxy face, index 1.5), and under the epoxy the
//       gold pads, the die and its bond wire. The die glows red (stand-in for 850 nm). Drawing only: same light on the paper.
// 31_0 (main view looks): the sensor case is drawn like a real molded optical-mouse sensor package (user photo):
//       grey speckled molded body, black base frame on the optical side, rounded-edge shading, gold ring around the
//       aperture, closed top with mold dimples and laser marking, 4 gold pins per X side (materials 19, 20).
//       Drawing only: CSSensor still uses IntersectHousing with the matte black reflectance. Sensor image unchanged.
// 30_0 (stage 7, paper): light spreads inside the paper. A sensor ray that sees paper point P gets the LED light that
//       entered at a nearby point P' (exponential distance, mean _SpreadDist; Arney et al. 1999). Ink is crossed twice
//       (at P' going in, at P coming out). Spread 0 = exactly as 29_0. Main view unchanged.
// 29_0 (main view fix): no more flicker on the sensor. The glass top and the sensor lie in the same plane, so both were hit
//       at the same distance and the winner changed from frame to frame. Now the sensor always wins inside its square.
// 28_0 (main view fix): the chip glass touches the sensor (no air gap, as on the real chip). A view ray inside the glass
//       that reaches the glass top lands on the sensor (or on the die outside it): no total reflection, no extra bend.
//       Seen from above, a ray passing the sensor enters the glass with the right bend. Sensor physics unchanged.
// 27_0 (view): one show/hide switch per main-view object (_ShowMask bits). Drawing only: the sensor kernel (CSSensor)
//       always uses every object. Chief-ray arrows split into up (lens -> sensor) and down (lens -> surface).
// 26_0 (speed): vignetting check in C# only on changes (that was the 23_0 frame drop). Stray ray on 1 of every 16 grid
//       points (4 x 4 spacing), weighted x 16, same average. Stray path skips the fiber-shadow search (invisible in a haze).
// 25_0 (speed + looks): main view bounces limited (_MainBounces, roulette from bounce 3), stray ray only on
//       selected frames (_StrayThisFrame, last stray value kept), dark silicon die drawn above the chip glass (material 18).
// 24_0 (stage 6.3): stray light on the sensor. (1) housing bounce: pixel -> black housing -> pinhole -> lens -> paper,
//       (2) lens ghosts: random reflect / pass at each lens face, (3) natural falloff (cos^4). Clean and stray light are
//       kept apart (SensorImage: r = shown, g = clean, b = stray). CSMain: Russian roulette now boosts the survivors.
// 23_0 (stage 6.2): chip glass 0.405 mm on the die. Sensor rays bend at the glass bottom (Snell), the floor test uses the
//       bent ray, each ray x glass transmission. Pinhole on the lens axis (_PinholeXZ), chip/housing off the axis. Glass drawn in the main view.
// 22_0: CSSensor runs one GPU thread per ray: one thread group per pixel, an N x N grid of rays inside the pixel
//       (kernels CSSensor4 / CSSensor8 / CSSensor16), summed in shared memory. The ray path is unchanged.
// 21_0: identical to 16_0_to_20_0 (groups per tile are made in Main_SimulationSensor_21_0.cs
// 20_0: surface marks (dot, cross, line, square) painted into a reflectance map that works on every surface. Based on 16_0_to_19_0 (stage 6.1 vignetting kept).

#define SAMPLES_PER_FRAME 64
#define GLASS_ENV_COLOR float3(2.0f, 2.2f, 2.6f)   // brightness of the environment reflected by the glass
#define LED_DISPLAY_MIN_NM 650.0f                   // 17_0: main view only - LED window glows from here to 780 nm (red stand-in for 850 nm)
#define LED_DISPLAY_COLOR float3(1.0f, 0.08f, 0.05f) // 17_0: main view only - red tint of the LED light on the paper (display color, not measured)
#define HOUSING_BLACK float3(0.04f, 0.04f, 0.04f)    // 17_0: matte black plastic, 4 % (24_0: carbon black, near-infrared reflectance 0.04, LBNL pigment database)

// --- Scale: 1 scene unit = 10 mm (1 cm) ---
#define MM_TO_UNIT 0.1f
#define T_EPS 0.0001f   // ray-hit tolerance (was 0.001 when 1 unit = 1 mm)

// --- Arrow head (cone) at the end of each chief-ray vector ---
#define ARROW_HEAD_RADIUS 3.0f    // cone base radius / drawn line radius
#define ARROW_HEAD_LENGTH 3.0f    // cone length / cone base radius
#define ARROW_HEAD_MAX    0.45f   // largest cone base radius / pixel spacing (keeps neighbouring cones apart)

// --- Plane settings ---
float3 _SensorCenter;
float2 _SensorHalfSize;
float  _SensorGridEnabled;

// 14_0: paper surface (height map of fibers, made in C#, values in scene units, mean height 0)
float3 _PatchCenter;         // y = mean height of the paper
float  _PatchHalfSize;
Texture2D<float> _PaperHeight;
SamplerState sampler_PaperHeight;   // repeat + bilinear, from the texture settings
float  _PaperHeightMin;      // lowest point of the map
float  _PaperHeightMax;      // highest point of the map
float  _PaperTileSize;       // size of one map tile
float  _PaperTexel;          // size of one map texel
float  _PaperReflectance;    // matte reflectance (0..1)
Texture2D<float> _MarkMap;   // 20_0: mark coverage (0 = surface, 1 = ink), same tile as _PaperHeight
float  _MarkReflectance;     // 20_0: reflectance of the ink
float  _MarksEnabled;        // 20_0: 1 = show the marks
float  _PaperRefDist2;       // squared LED distance to the paper point on the sensor axis

// Sensor housing (open top box, floor with a round pinhole)
float3 _HousingCenter;       // x,z = axis of the housing, y = underside of the floor
float3 _HousingSize;         // x = half width, y = total height, z = half depth
float  _HousingWall;         // side wall thickness
float  _HousingFloor;        // 12_0: floor (pinhole plate) thickness, separate from the walls
float2 _PinholeXZ;           // 23_0: pinhole / lens axis (x, z); the housing and holder are centered on the chip instead
float3 _ChipGlassCenter;     // 23_0: chip glass block (main view)
float3 _ChipGlassHalf;
float  _PinholeRadius;       // radius of the hole in the middle of the floor
float  _HousingWallBottom;   // 16_0: light shield - the walls reach down to this height (below the floor)

// 46_0 LED (Lite-On LTE-C216-P-W). _LightPosition and _LedAim: the light at the pipe exit (it lights the paper).
// _LedBodyWin, _LedBodyAim, _LedBodyAxisW: the LED body on the light pipe face.
float3 _LedAim;              // light aim: from the pipe exit toward the paper spot
float3 _LedAxisL;            // body length direction
float3 _LedBodyAxisW;        // body width direction (46_0)
float3 _LedBodyWin;          // 46_0 body: window centre on the light pipe face
float3 _LedBodyAim;          // 46_0 body: window normal, into the light pipe
float3 _LedHalf;             // half sizes: x = length, y = along the aim (body height), z = width
float  _LedBase;             // base thickness, at the back of the body
float  _LedWindowRadius;     // round window on the front face
float  _LedBeamPower;        // beam pattern cos^m

// Mouse optics
float  _LensY;
float  _LensRadius;
int    _MainBounces;         // 25_0: most bounces of a main-view ray
float3 _ChipDieCenter;       // 25_0: silicon die block (main view)
float3 _ChipDieHalf;          // 24_0: 0 = all light, 1 = clean only, 2 = stray only
float  _ShowSensorImage;
float  _SpreadDist;          // 30_0: mean distance light travels inside the paper before coming back out (scene units, 0 = off)
int    _ShowMask;            // 27_0: main view objects, one bit each (see ShowObj)
static float gMarkView = 1.0f;   // 27_0: 1 = marks drawn; set to 0 in CSMain when Show Marks is off (sensor keeps 1)
// 27_0: 0 surface, 1 marks, 2 ground, 3 LED body, 4 LED glow, 5 lens, 6 lens holder, 7 housing floor, 8 housing walls,
//       9 chip glass, 10 silicon die, 11 sensor plane, 12 sensor image, 13 sensor grid, 14 arrows up, 15 arrows down, 16 axes
//       31_0: 17 case pins, 18 case top face, 19 real case look (off = matte black housing as in 30_0)
bool ShowObj(int k) { return ((_ShowMask >> k) & 1) != 0; }
float4 _PinSize;             // 31_0: x = width, y = thickness, z = out from the wall, w = rise above the case top (units)
float4 _PinPlace;            // 31_0: x = exit height, y = pitch along Z, z = case top height (units)
float  _CaseBevel;           // 31_0: rounded-edge shading width (units, shading only)
float  _LedDieGlow;          // 32_0: red glow of the LED die in the main view (drawing only). Show bit 20 = real LED look
float  _LensCurvRadius;
float  _LensThickness;
float  _LensIndex;
float3 _HolderCenter;        // 17_0: lens holder plate center (one clear piece with the lens)
float3 _HolderHalfSize;      // 17_0: x = half width, y = half thickness, z = half depth (inside of the walls)

struct Ray {
    float3 origin;
    float3 direction;
    float wavelength;
};

struct HitRecord {
    bool didIntersect;
    float t;
    float3 position;
    float3 normal;
    int materialID;
};
RWTexture2D<float4> SensorImage;

float4x4 _CameraToWorld;
float4x4 _CameraInverseProjection;
float _Time;

float4 _LightPosition;
float _LightIntensity;
float _IntensityClamp;

// --- PRNG Subsystem ---
uint GenerateSeed(uint2 id, uint width, float time) {
    uint timeSeed = asuint(time);
    uint state = id.y * width + id.x;
    state ^= timeSeed;
    state = state * 277803737u + 289133645u;
    return state;
}

float NextRandom(inout uint state) {
    state = state * 747796405u + 289133645u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (float)((word >> 22u) ^ word) / 4294967295.0f;
}

float3 RandomInUnitSphere(inout uint state) {
    while (true) {
        float3 p = float3(NextRandom(state)*2.0f-1.0f, NextRandom(state)*2.0f-1.0f, NextRandom(state)*2.0f-1.0f);
        if (dot(p, p) < 1.0f) return p;
    }
    return float3(0,0,0);
}

float3 RotateAroundAxis(float3 v, float3 axis, float angle) {
    axis = normalize(axis);
    float s = sin(angle);
    float c = cos(angle);
    return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0f - c);
}

float Hash21(float2 p) {
    float3 p3 = frac(float3(p.x, p.y, p.x) * 0.1031f);
    p3 += dot(p3, p3.yzx + 33.33f);
    return frac((p3.x + p3.y) * p3.z);
}

float ValueNoise(float2 p) {
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0f - 2.0f * f);
    float a = Hash21(i);
    float b = Hash21(i + float2(1, 0));
    float c = Hash21(i + float2(0, 1));
    float d = Hash21(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float SurfaceHeight(float2 xz) {
    // 14_0: paper fiber height map, repeated every _PaperTileSize
    return _PaperHeight.SampleLevel(sampler_PaperHeight, xz / _PaperTileSize, 0);
}

// 20_0: reflectance at a surface point = surface value, or the ink value where a mark is painted
float SurfaceReflectance(float3 pos) {
    float cov = _MarkMap.SampleLevel(sampler_PaperHeight, pos.xz / _PaperTileSize, 0) * _MarksEnabled * gMarkView;   // 27_0: _MarksEnabled = physics (Marks Active), gMarkView = drawing
    return lerp(_PaperReflectance, _MarkReflectance, saturate(cov));
}

float EvaluateEmission(int matID, float wavelength) {
    // 17_0: the real LED is 850 nm (invisible). Main view only: the window glows in the visible red end
    // (650-780 nm) as a stand-in color. x 400/130 keeps the same total power as the old 380-780 nm glow.
    if (matID == 4) return (wavelength >= LED_DISPLAY_MIN_NM) ? _LightIntensity * (400.0f / (780.0f - LED_DISPLAY_MIN_NM)) : 0.0f;
    return 0.0f;
}

float EvaluateSkyEmission(float wavelength, float3 rayDir) {
    return 0.0f;
}

float3 WavelengthToXYZ(float wave) {
    float x1 = 1.065f * exp(-0.5f * ((wave - 595.8f) / 33.4f) * ((wave - 595.8f) / 33.4f));
    float x2 = 0.366f * exp(-0.5f * ((wave - 446.8f) / 18.2f) * ((wave - 446.8f) / 18.2f));
    return float3(x1 + x2, 1.014f * exp(-0.5f * ((wave - 556.4f) / 40.4f) * ((wave - 556.4f) / 40.4f)), 1.839f * exp(-0.5f * ((wave - 446.8f) / 22.7f) * ((wave - 446.8f) / 22.7f)));
}

float3 XYZToRGB(float3 xyz) {
    return float3(2.975424f * xyz.x - 1.402930f * xyz.y - 0.453346f * xyz.z, -0.923164f * xyz.x + 1.832263f * xyz.y + 0.035174f * xyz.z, 0.053158f * xyz.x - 1.936616f * xyz.y + 1.050730f * xyz.z);
}

// --- Intersections ---
void IntersectSphere(Ray ray, inout HitRecord bestHit, float3 center, float radius, int matID) {
    float3 oc = ray.origin - center;
    float b = dot(oc, ray.direction);
    float c = dot(oc, oc) - radius * radius;
    float discriminant = b * b - c;
    if (discriminant < 0.0f) return;
    float t = -b - sqrt(discriminant);
    if (t <= T_EPS) t = -b + sqrt(discriminant);
    if (t > T_EPS && t < bestHit.t) {
        bestHit.didIntersect = true;
        bestHit.t = t;
        bestHit.position = ray.origin + t * ray.direction;
        bestHit.normal = normalize(bestHit.position - center);
        bestHit.materialID = matID;
    }
}

void IntersectPlane(Ray ray, inout HitRecord bestHit, float3 planeOrigin, float3 planeNormal, int matID) {
    float denom = dot(planeNormal, ray.direction);
    if (abs(denom) > 1e-6f) {
        float t = dot(planeOrigin - ray.origin, planeNormal) / denom;
        if (t > T_EPS && t < bestHit.t) {
            bestHit.didIntersect = true;
            bestHit.t = t;
            bestHit.position = ray.origin + t * ray.direction;
            bestHit.normal = planeNormal;
            bestHit.materialID = matID;
        }
    }
}

void IntersectSensorPlane(Ray ray, inout HitRecord bestHit, float3 center, float halfWidth, float halfDepth, int matID) {
    float3 normal = float3(0.0f, -1.0f, 0.0f);
    float denom = dot(normal, ray.direction);
    if (abs(denom) > 1e-6f) {
        float t = dot(center - ray.origin, normal) / denom;
        if (t > T_EPS && t < bestHit.t) {
            float3 hitPos = ray.origin + t * ray.direction;
            float2 localPos = hitPos.xz - center.xz;
            if (abs(localPos.x) <= halfWidth && abs(localPos.y) <= halfDepth) {
                bestHit.didIntersect = true;
                bestHit.t = t;
                bestHit.position = hitPos;
                bestHit.normal = (denom < 0.0f) ? normal : -normal;
                bestHit.materialID = matID;
            }
        }
    }
}

void IntersectLensCap(Ray ray, inout HitRecord bestHit, float3 c, float sgn, int matID) {
    float R = _LensCurvRadius;
    float3 sc = float3(c.x, c.y + sgn * (0.5f * _LensThickness - R), c.z);
    float3 oc = ray.origin - sc;
    float b = dot(oc, ray.direction);
    float cc = dot(oc, oc) - R * R;
    float disc = b * b - cc;
    if (disc < 0.0f) return;
    float sq = sqrt(disc);
    [unroll]
    for (int j = 0; j < 2; j++) {
        float t = (j == 0) ? (-b - sq) : (-b + sq);
        if (t > T_EPS && t < bestHit.t) {
            float3 p = ray.origin + t * ray.direction;
            float2 dxz = p.xz - c.xz;
            if (sgn * (p.y - c.y) >= 0.0f && dot(dxz, dxz) <= _LensRadius * _LensRadius * 1.0001f) {
                bestHit.didIntersect = true;
                bestHit.t = t;
                bestHit.position = p;
                bestHit.normal = (p - sc) / R;
                bestHit.materialID = matID;
            }
        }
    }
}

// 17_0: lens caps only. With the holder plate the lens side (edge cylinder) is joined to the plate, so it is not a surface.
void IntersectLensCaps(Ray ray, inout HitRecord bestHit, float3 c, int matID) {
    IntersectLensCap(ray, bestHit, c,  1.0f, matID);
    IntersectLensCap(ray, bestHit, c, -1.0f, matID);
}

// 17_0: lens holder plate = a clear box with a round hole the lens fills (one piece with the lens, same material).
// Outside the plate: the bottom face is the glass surface (matGlass).
// Inside the plate: the top face is glued to the floor and the sides touch the walls, so leaving there = black housing (matHousing).
// Faces inside the hole (r < lens radius) belong to the lens and are skipped.
void IntersectLensHolder(Ray ray, inout HitRecord bestHit, int matGlass, int matHousing) {
    float3 bmin = _HolderCenter - _HolderHalfSize;
    float3 bmax = _HolderCenter + _HolderHalfSize;
    float3 invD = 1.0f / ray.direction;
    float3 ta = (bmin - ray.origin) * invD;
    float3 tb = (bmax - ray.origin) * invD;
    float3 tmn = min(ta, tb);
    float3 tmx = max(ta, tb);
    float t0 = max(max(tmn.x, tmn.y), tmn.z);
    float t1 = min(min(tmx.x, tmx.y), tmx.z);
    if (!(t1 > t0 && t1 > T_EPS)) return;
    float r2 = _LensRadius * _LensRadius;

    // Entry face (ray comes from outside)
    if (t0 > T_EPS) {
        float3 p = ray.origin + t0 * ray.direction;
        float2 rel = p.xz - _PinholeXZ;   // 23_0: lens hole on the lens axis
        if (dot(rel, rel) > r2) {
            if (t0 < bestHit.t) {
                float3 n;
                if (tmn.x >= tmn.y && tmn.x >= tmn.z) n = float3(-sign(ray.direction.x), 0.0f, 0.0f);
                else if (tmn.y >= tmn.z)              n = float3(0.0f, -sign(ray.direction.y), 0.0f);
                else                                  n = float3(0.0f, 0.0f, -sign(ray.direction.z));
                bestHit.didIntersect = true;
                bestHit.t = t0;
                bestHit.position = p;
                bestHit.normal = n;
                bestHit.materialID = matGlass;
            }
            return;
        }
    }

    // Exit face (ray is inside the plate, or entered through the lens hole)
    float3 q = ray.origin + t1 * ray.direction;
    float2 relq = q.xz - _PinholeXZ;   // 23_0
    if (dot(relq, relq) <= r2 || t1 >= bestHit.t) return;
    float3 nOut;   // outward normal of the exit face
    bool bottom = false;
    if (tmx.x <= tmx.y && tmx.x <= tmx.z)      nOut = float3(sign(ray.direction.x), 0.0f, 0.0f);
    else if (tmx.y <= tmx.z)                   { nOut = float3(0.0f, sign(ray.direction.y), 0.0f); bottom = ray.direction.y < 0.0f; }
    else                                       nOut = float3(0.0f, 0.0f, sign(ray.direction.z));
    bestHit.didIntersect = true;
    bestHit.t = t1;
    bestHit.position = q;
    bestHit.normal = bottom ? nOut : -nOut;   // glass: outward normal; housing: faces back into the plate
    bestHit.materialID = bottom ? matGlass : matHousing;
}

// --- Sensor housing ---
// Ray against an axis-aligned box. Returns the entry and exit distances and the normal of the entry face.
bool BoxSlab(Ray ray, float3 bmin, float3 bmax, out float t0, out float t1, out float3 n0) {
    float3 invD = 1.0f / ray.direction;
    float3 ta = (bmin - ray.origin) * invD;
    float3 tb = (bmax - ray.origin) * invD;
    float3 tmn = min(ta, tb);
    float3 tmx = max(ta, tb);
    t0 = max(max(tmn.x, tmn.y), tmn.z);
    t1 = min(min(tmx.x, tmx.y), tmx.z);
    if (tmn.x >= tmn.y && tmn.x >= tmn.z)      n0 = float3(-sign(ray.direction.x), 0.0f, 0.0f);
    else if (tmn.y >= tmn.z)                   n0 = float3(0.0f, -sign(ray.direction.y), 0.0f);
    else                                       n0 = float3(0.0f, 0.0f, -sign(ray.direction.z));
    return t1 > t0 && t1 > T_EPS;
}

void IntersectHousingBox(Ray ray, inout HitRecord bestHit, float3 bmin, float3 bmax, int matID) {
    float t0, t1; float3 n;
    if (!BoxSlab(ray, bmin, bmax, t0, t1, n)) return;
    if (t0 > T_EPS && t0 < bestHit.t) {
        bestHit.didIntersect = true;
        bestHit.t = t0;
        bestHit.position = ray.origin + t0 * ray.direction;
        bestHit.normal = n;
        bestHit.materialID = matID;
    }
}

// Floor plate with a round hole (the pinhole) through its middle.
void IntersectHousingFloor(Ray ray, inout HitRecord bestHit, float3 bmin, float3 bmax, float2 axisXZ, float holeR, int matID) {
    float t0, t1; float3 n;
    if (!BoxSlab(ray, bmin, bmax, t0, t1, n)) return;
    if (t0 <= T_EPS) return;

    float3 p = ray.origin + t0 * ray.direction;
    float2 rel = p.xz - axisXZ;
    if (dot(rel, rel) > holeR * holeR) {
        if (t0 < bestHit.t) {
            bestHit.didIntersect = true;
            bestHit.t = t0;
            bestHit.position = p;
            bestHit.normal = n;
            bestHit.materialID = matID;
        }
        return;
    }

    // The ray enters through the hole: it can still hit the wall of the hole before leaving the plate.
    float2 d = ray.direction.xz;
    float a = dot(d, d);
    if (a < 1e-10f) return;                         // vertical ray: passes straight through
    float2 o = ray.origin.xz - axisXZ;
    float b = dot(o, d);
    float cc = dot(o, o) - holeR * holeR;
    float disc = b * b - a * cc;
    if (disc < 0.0f) return;
    float tw = (-b + sqrt(disc)) / a;               // where the ray leaves the hole
    if (tw > t0 && tw < t1 && tw < bestHit.t) {
        float3 pw = ray.origin + tw * ray.direction;
        float2 rr = pw.xz - axisXZ;
        bestHit.didIntersect = true;
        bestHit.t = tw;
        bestHit.position = pw;
        bestHit.normal = float3(-rr.x, 0.0f, -rr.y) / max(holeR, 1e-6f);   // faces the axis
        bestHit.materialID = matID;
    }
}

// 23_0: chip glass block (main view). Entry face from outside, or the exit face when the ray is inside the glass.
void IntersectChipGlass(Ray ray, inout HitRecord bestHit, int matID) {
    float3 bmin = _ChipGlassCenter - _ChipGlassHalf;
    float3 bmax = _ChipGlassCenter + _ChipGlassHalf;
    float t0, t1; float3 n0;
    if (!BoxSlab(ray, bmin, bmax, t0, t1, n0)) return;
    float t = t0 > T_EPS ? t0 : t1;
    if (t <= T_EPS || t >= bestHit.t) return;
    float3 p = ray.origin + t * ray.direction;
    float3 n = n0;
    // 29_0: entering through the TOP face inside the sensor square = this is the sensor, drawn by IntersectSensorPlane.
    // Same plane, same distance: without this the two took turns (flicker).
    if (t0 > T_EPS && n0.y > 0.5f && ShowObj(11)) {
        float2 relS = p.xz - _SensorCenter.xz;
        if (abs(relS.x) <= _SensorHalfSize.x && abs(relS.y) <= _SensorHalfSize.y) return;
    }
    if (t0 <= T_EPS) {   // leaving: outward normal of the nearest face
        float3 dl = abs(p - bmin), dh = abs(bmax - p);
        float m = min(min(min(dl.x, dl.y), min(dl.z, dh.x)), min(dh.y, dh.z));
        n = m == dl.x ? float3(-1, 0, 0) : m == dh.x ? float3(1, 0, 0) : m == dl.y ? float3(0, -1, 0) : m == dh.y ? float3(0, 1, 0) : m == dl.z ? float3(0, 0, -1) : float3(0, 0, 1);
    }
    // 28_0: leaving through the TOP face = the glass is bonded to the die there. The ray reaches the sensor (inside the
    // sensor square) or the die, straight from the glass: no glass-to-air step, so no total reflection and no extra bend.
    if (t0 <= T_EPS && n.y > 0.5f) {
        float2 rel = p.xz - _SensorCenter.xz;
        bool onSensor = abs(rel.x) <= _SensorHalfSize.x && abs(rel.y) <= _SensorHalfSize.y;
        if (onSensor && ShowObj(11)) { bestHit.didIntersect = true; bestHit.t = t; bestHit.position = p; bestHit.normal = float3(0, -1, 0); bestHit.materialID = 10; return; }
        if (ShowObj(10))             { bestHit.didIntersect = true; bestHit.t = t; bestHit.position = p; bestHit.normal = float3(0, -1, 0); bestHit.materialID = 18; return; }
    }
    bestHit.didIntersect = true;
    bestHit.t = t;
    bestHit.position = p;
    bestHit.normal = n;
    bestHit.materialID = matID;
}

// 25_0: silicon die (main view only): a dark opaque box above the chip glass
void IntersectChipDie(Ray ray, inout HitRecord bestHit, int matID) {
    IntersectHousingBox(ray, bestHit, _ChipDieCenter - _ChipDieHalf, _ChipDieCenter + _ChipDieHalf, matID);
}

// 27_0: housing for the main view, floor and walls each on their own switch (same shapes as IntersectHousing)
void IntersectHousingParts(Ray ray, inout HitRecord bestHit, int matID, bool floorOn, bool wallsOn) {
    float3 c = _HousingCenter;
    float hw = _HousingSize.x;
    float hd = _HousingSize.z;
    float y0 = c.y;
    float y1 = c.y + _HousingSize.y;
    float w  = _HousingWall;
    float yw = min(_HousingWallBottom, y0);
    if (floorOn)
        IntersectHousingFloor(ray, bestHit, float3(c.x - hw, y0, c.z - hd), float3(c.x + hw, y0 + _HousingFloor, c.z + hd), _PinholeXZ, _PinholeRadius, matID);
    if (wallsOn) {
        IntersectHousingBox(ray, bestHit, float3(c.x - hw,     yw, c.z - hd),     float3(c.x - hw + w, y1, c.z + hd),     matID);
        IntersectHousingBox(ray, bestHit, float3(c.x + hw - w, yw, c.z - hd),     float3(c.x + hw,     y1, c.z + hd),     matID);
        IntersectHousingBox(ray, bestHit, float3(c.x - hw + w, yw, c.z - hd),     float3(c.x + hw - w, y1, c.z - hd + w), matID);
        IntersectHousingBox(ray, bestHit, float3(c.x - hw + w, yw, c.z + hd - w), float3(c.x + hw - w, y1, c.z + hd),     matID);
    }
}

// 31_0: gold pins (main view only). 4 per X side, centered along Z. Each pin = a wider shoulder leaving the wall
// plus a leg bent up toward the PCB.
void IntersectCasePins(Ray ray, inout HitRecord bestHit, int matID) {
    float3 c = _HousingCenter;
    float hw = _HousingSize.x;
    float w = _PinSize.x, t = _PinSize.y, rise = _PinSize.w;
    float L = max(_PinSize.z, t);
    float ye = _PinPlace.x, p = _PinPlace.y, yt = _PinPlace.z;
    float zHalf = 1.5f * p + 0.65f * w;
    [unroll] for (int s = 0; s < 2; s++) {
        float sg = s == 0 ? -1.0f : 1.0f;
        float xa = c.x + sg * hw, xb = c.x + sg * (hw + L);
        float xc = c.x + sg * (hw + L - t);
        // speed: one box around the 4 pins of this side first; most rays miss it and skip the 8 pin boxes
        float bt0, bt1; float3 bn;
        if (!BoxSlab(ray, float3(min(xa, xb), ye, c.z - zHalf), float3(max(xa, xb), yt + rise, c.z + zHalf), bt0, bt1, bn)) continue;
        if (bt0 >= bestHit.t) continue;
        [loop] for (int k = 0; k < 4; k++) {
            float zc = c.z + ((float)k - 1.5f) * p;
            IntersectHousingBox(ray, bestHit, float3(min(xa, xb), ye, zc - 0.65f * w), float3(max(xa, xb), ye + t, zc + 0.65f * w), matID);
            IntersectHousingBox(ray, bestHit, float3(min(xc, xb), ye, zc - 0.5f * w),  float3(max(xc, xb), yt + rise, zc + 0.5f * w), matID);
        }
    }
}

// 31_0: closed top face of the case, flush with the chip top (drawn 2 x the hit tolerance above it so it never ties
// with the die top or the wall rims). Seen from above only.
void IntersectCaseTop(Ray ray, inout HitRecord bestHit, int matID) {
    if (ray.direction.y >= 0.0f) return;
    float yTop = _PinPlace.z + 2.0f * T_EPS;
    float t = (yTop - ray.origin.y) / ray.direction.y;
    if (t <= T_EPS || t >= bestHit.t) return;
    float3 q = ray.origin + t * ray.direction;
    float2 rel = q.xz - _HousingCenter.xz;
    if (abs(rel.x) > _HousingSize.x || abs(rel.y) > _HousingSize.z) return;
    bestHit.didIntersect = true;
    bestHit.t = t;
    bestHit.position = q;
    bestHit.normal = float3(0.0f, 1.0f, 0.0f);
    bestHit.materialID = matID;
}

// 31_0: case look. Returns the shaded color of a case point (material 19). Zones follow the photo:
// grey molded body, black base frame on the optical (paper) side, grey optical face with a gold ring around the
// aperture, closed grey top with dimples and laser marking, black inside the cavity.
float RingMask(float2 q, float2 c, float r, float wdt) { return abs(length(q - c) - r) < wdt * 0.5f ? 1.0f : 0.0f; }
float DiscMask(float2 q, float2 c, float r) { return length(q - c) < r ? 1.0f : 0.0f; }

float3 CaseShade(float3 pos, float3 n, float3 rd) {
    float3 c = _HousingCenter;
    float hw = _HousingSize.x, hd = _HousingSize.z;
    float y0 = c.y, y1 = _PinPlace.z;
    float yFloorTop = y0 + _HousingFloor;
    float yw = min(_HousingWallBottom, y0);
    float3 rel = pos - c;
    float eps = 3.0f * T_EPS;
    bool outerX = abs(rel.x) >= hw - eps;
    bool outerZ = abs(rel.z) >= hd - eps;
    bool topFace = n.y > 0.5f && pos.y >= y1 - eps;
    bool floorUnder = n.y < -0.5f && abs(pos.y - y0) < eps && !outerX && !outerZ;
    bool outerSide = (abs(n.x) > 0.5f && outerX) || (abs(n.z) > 0.5f && outerZ);

    // rounded edges: tilt the normal near the outer edges (shading only)
    if ((outerSide || topFace) && _CaseBevel > 0.0f) {
        float3 add = float3(0.0f, 0.0f, 0.0f);
        float dx = hw - abs(rel.x), dz = hd - abs(rel.z);
        if (abs(n.x) < 0.5f && dx < _CaseBevel) add.x += sign(rel.x) * (1.0f - dx / _CaseBevel);
        if (abs(n.z) < 0.5f && dz < _CaseBevel) add.z += sign(rel.z) * (1.0f - dz / _CaseBevel);
        if (abs(n.y) < 0.5f && y1 - pos.y < _CaseBevel) add.y += 1.0f - (y1 - pos.y) / _CaseBevel;
        if (abs(n.y) < 0.5f && pos.y - yw < _CaseBevel) add.y -= 1.0f - (pos.y - yw) / _CaseBevel;
        n = normalize(n + add);
    }

    // molded plastic grain (fine speckle + rare bright flecks), in mm on the face plane
    float3 pm = pos / MM_TO_UNIT;
    float2 uvp = abs(n.y) > 0.5f ? pm.xz : (abs(n.x) > 0.5f ? pm.zy : pm.xy);
    float grain = 0.6f * ValueNoise(uvp * 90.0f) + 0.4f * ValueNoise(uvp * 260.0f);
    float fleck = step(0.985f, Hash21(floor(uvp * 300.0f)));
    float3 grey = float3(0.40f, 0.41f, 0.42f) * (0.82f + 0.36f * grain) + fleck * 0.22f;
    float3 black = float3(0.035f, 0.035f, 0.038f) * (0.85f + 0.3f * grain);

    float3 albedo = black;   // cavity inside, skirt underside, floor top
    if (topFace) {
        albedo = grey;
        float2 q = rel.xz;
        float s = min(hw, hd);
        // center ejector hole with a darker rim
        if (length(q) < 0.13f * s) albedo = length(q) < 0.10f * s ? float3(0.03f, 0.03f, 0.03f) : grey * 0.45f;
        // ring of 8 small dimples
        [loop] for (int k = 0; k < 8; k++) {
            float a = (float)k * 0.785398f;
            if (DiscMask(q, 0.42f * s * float2(cos(a), sin(a)), 0.045f * s) > 0.5f) albedo = grey * 0.30f;
        }
        // two mold rings near one corner, logo circle near the other
        if (RingMask(q, float2(-0.62f * hw, 0.72f * hd), 0.09f * s, 0.02f * s) + RingMask(q, float2(-0.36f * hw, 0.72f * hd), 0.09f * s, 0.02f * s) > 0.5f) albedo = grey * 0.45f;
        if (RingMask(q, float2(0.62f * hw, 0.70f * hd), 0.13f * s, 0.022f * s) > 0.5f) albedo = float3(0.70f, 0.71f, 0.72f);
        if (abs(q.x - 0.62f * hw) < 0.02f * s && abs(q.y - 0.70f * hd) < 0.07f * s) albedo = float3(0.70f, 0.71f, 0.72f);
        // laser marking: two rows of dot-matrix glyphs (lighter grey), near the -Z edge
        float gh = 0.11f * s, gw = 0.065f * s, gap = 0.035f * s;
        [loop] for (int row = 0; row < 2; row++) {
            float vy = -0.50f * hd - (float)row * (gh + gap);
            float2 lq = float2(q.x + 0.55f * hw, q.y - vy);           // row origin at the left
            if (lq.x >= 0.0f && lq.y >= -gh * 0.5f && lq.y <= gh * 0.5f) {
                float gi = floor(lq.x / (gw + gap));
                float gx = lq.x - gi * (gw + gap);
                if (gi < (row == 0 ? 5.0f : 4.0f) && gx < gw) {
                    float2 cell = floor(float2(gx / gw * 3.0f, (lq.y / gh + 0.5f) * 5.0f));
                    if (Hash21(cell + float2(gi * 7.0f + row * 31.0f, 3.0f)) > 0.42f) albedo = float3(0.72f, 0.73f, 0.74f);
                }
            }
        }
    }
    else if (outerSide) {
        albedo = pos.y < yFloorTop ? black : grey;   // black base frame on the optical side, grey body above
    }
    else if (floorUnder) {
        // optical face: grey, with the amber aperture disc and its dark ring around the pinhole (photo)
        albedo = grey * 0.85f;
        float r = length(pos.xz - _PinholeXZ);
        float R = _PinholeRadius;
        if (r < 2.6f * R) albedo = float3(0.62f, 0.46f, 0.13f) * (0.9f + 0.2f * grain);
        if (r > 1.75f * R && r < 1.95f * R) albedo = float3(0.10f, 0.08f, 0.03f);
        if (r > 2.45f * R && r < 2.6f * R) albedo = float3(0.85f, 0.70f, 0.30f);
    }

    float3 L = normalize(_LightPosition.xyz - pos);
    float ndl = saturate(dot(n, L));
    float facing = abs(dot(n, -rd));
    float3 H = normalize(L - rd);
    float spec = 0.10f * pow(saturate(dot(n, H)), 60.0f) + 0.05f * pow(facing, 40.0f);
    return albedo * (0.30f + 0.40f * facing + 0.45f * ndl) + spec;
}

// 31_0: gold-plated pin (material 20): metal, colored highlights
float3 GoldShade(float3 pos, float3 n, float3 rd) {
    float3 gold = float3(1.00f, 0.72f, 0.30f);
    float3 L = normalize(_LightPosition.xyz - pos);
    float3 H = normalize(L - rd);
    float facing = abs(dot(n, -rd));
    float diffuse = 0.12f + 0.45f * pow(facing, 1.5f) + 0.25f * saturate(dot(n, L));
    float spec = 1.2f * pow(saturate(dot(n, H)), 40.0f) + 0.6f * pow(facing, 30.0f);
    return gold * (diffuse + spec);
}

// 27_0: optics objects of the main view, each on its own switch
void IntersectOpticsMV(Ray ray, inout HitRecord hit, float3 lensCenter) {
    if (ShowObj(11)) IntersectSensorPlane(ray, hit, _SensorCenter, _SensorHalfSize.x, _SensorHalfSize.y, 10);
    if (ShowObj(5))  IntersectLensCaps(ray, hit, lensCenter, 12);
    if (ShowObj(6))  IntersectLensHolder(ray, hit, 12, 14);
    int caseMat = ShowObj(19) ? 19 : 14;   // 31_0: real case look or plain matte black
    IntersectHousingParts(ray, hit, caseMat, ShowObj(7), ShowObj(8));
    if (ShowObj(9))  IntersectChipGlass(ray, hit, 12);
    if (ShowObj(10)) IntersectChipDie(ray, hit, 18);
    if (ShowObj(17)) IntersectCasePins(ray, hit, 20);        // 31_0
    if (ShowObj(18)) IntersectCaseTop(ray, hit, caseMat);    // 31_0
}

// 16_0: LED body, a box turned to face the paper spot. Front face = window side (clear top), back = base.
// The round window on the front face glows (material 4), the rest of the body is material 17.
void IntersectLedBox(Ray ray, inout HitRecord bestHit) {
    float3 c = _LedBodyWin - _LedBodyAim * _LedHalf.y;   // body center, behind the window face
    float3 o = ray.origin - c;
    Ray lr;
    lr.origin = float3(dot(o, _LedAxisL), dot(o, _LedBodyAim), dot(o, _LedBodyAxisW));
    lr.direction = float3(dot(ray.direction, _LedAxisL), dot(ray.direction, _LedBodyAim), dot(ray.direction, _LedBodyAxisW));
    lr.wavelength = 0.0f;
    float t0, t1; float3 n;
    if (!BoxSlab(lr, -_LedHalf, _LedHalf, t0, t1, n)) return;
    if (t0 <= T_EPS || t0 >= bestHit.t) return;
    float3 lp = lr.origin + t0 * lr.direction;
    bool onWindow = n.y > 0.5f && dot(lp.xz, lp.xz) < _LedWindowRadius * _LedWindowRadius;
    bestHit.didIntersect = true;
    bestHit.t = t0;
    bestHit.position = ray.origin + t0 * ray.direction;
    bestHit.normal = n.x * _LedAxisL + n.y * _LedBodyAim + n.z * _LedBodyAxisW;
    bestHit.materialID = onWindow ? 4 : 17;
}

// 32_0: real chip LED look (material 17). Local frame: x = length, y = along the aim (front face = +y), z = width.
// Base (back part): white substrate, gold terminals wrapped around both ends, green polarity mark on the underside.
// Top (front part): clear epoxy. The view ray is bent into the epoxy and followed down to the substrate top, where the
// gold pads, the die and the bond wire are drawn. A ray that leaves through a side wall shows the pale epoxy only.
float3 LedShade(float3 pos, float3 nW, float3 rdW, bool glowOn) {
    float3 c = _LedBodyWin - _LedBodyAim * _LedHalf.y;
    float3 o = pos - c;
    float3 lp = float3(dot(o, _LedAxisL), dot(o, _LedBodyAim), dot(o, _LedBodyAxisW));
    float3 d  = float3(dot(rdW, _LedAxisL), dot(rdW, _LedBodyAim), dot(rdW, _LedBodyAxisW));
    float3 n  = float3(dot(nW, _LedAxisL), dot(nW, _LedBodyAim), dot(nW, _LedBodyAxisW));
    float hx = _LedHalf.x, hy = _LedHalf.y, hz = _LedHalf.z;
    float yb = -hy + _LedBase;                      // substrate top = bottom of the epoxy
    float mm = MM_TO_UNIT;
    float facing = abs(dot(n, -d));
    float3 white = float3(0.80f, 0.78f, 0.72f);
    float3 gold  = float3(0.95f, 0.70f, 0.28f);

    if (lp.y < yb - T_EPS) {
        // substrate base
        float2 uvp = (abs(n.y) > 0.5f ? lp.xz : (abs(n.x) > 0.5f ? lp.zy : lp.xy)) / mm;
        float grain = ValueNoise(uvp * 70.0f);
        float termLen = min(0.45f * mm, 0.6f * hx);
        float3 col = white * (0.9f + 0.2f * grain);
        bool isGold = false;
        if (abs(n.x) > 0.5f) { isGold = true; col = abs(lp.z) < 0.35f * hz ? gold * 0.35f : gold; }   // end face, with the dark half-hole groove
        else if (abs(lp.x) > hx - termLen) { isGold = true; col = gold; }                              // terminal wrapped onto the sides and underside
        else if (n.y < -0.5f && abs(lp.x) < 0.12f * hx && abs(lp.z) < 0.6f * hz) col = float3(0.10f, 0.42f, 0.20f);   // polarity mark
        float3 outB = col * (0.40f + 0.60f * facing);
        if (isGold) outB += gold * 0.6f * pow(facing, 20.0f);
        return outB;
    }

    // clear epoxy
    float3 inside = float3(0.50f, 0.55f, 0.57f) * (0.30f + 0.45f * facing);   // looking through to a far wall
    float3 r = refract(d, n, 1.0f / 1.5f);
    bool seesFloor = false;
    if (r.y < -1e-4f) {
        float t = (yb - lp.y) / r.y;
        float3 q = lp + t * r;
        if (abs(q.x) <= hx && abs(q.z) <= hz) {
            seesFloor = true;
            float3 col = white;
            float padZ = 0.80f * hz;
            bool padA = q.x < 0.18f * hx && abs(q.z) < padZ;        // die pad, reaches the center
            bool padB = q.x > 0.40f * hx && abs(q.z) < padZ;        // wire pad
            if (padA || padB) col = gold * 0.85f;
            if (q.x > 0.0f && q.x < 0.62f * hx && abs(q.z) < 0.02f * mm) col = float3(1.0f, 0.82f, 0.42f);   // bond wire
            float dh = 0.15f * mm;                                   // die 0.30 mm square
            bool onDie = abs(q.x) < dh && abs(q.z) < dh;
            if (onDie) col = length(q.xz) < 0.045f * mm ? gold : float3(0.09f, 0.09f, 0.11f);   // top contact on the dark die
            inside = col * (0.35f + 0.55f * saturate(-r.y));
            if (glowOn) {
                float dist = length(q.xz);
                float glow = (onDie ? 1.0f : 0.0f) + 0.35f * exp(-dist / (0.22f * mm));
                inside += LED_DISPLAY_COLOR * (_LedDieGlow * glow);
            }
        }
    }
    if (!seesFloor && glowOn) inside += LED_DISPLAY_COLOR * (_LedDieGlow * 0.04f);   // a little light scattered in the epoxy
    float fres = 0.04f + 0.96f * pow(1.0f - facing, 5.0f);
    float3 outE = lerp(inside, float3(0.90f, 0.95f, 1.00f), fres);
    if (n.y > 0.5f && abs(length(lp.xz) - _LedWindowRadius) < 0.02f * mm) outE += 0.10f;   // edge of the round window
    return outE;
}

void IntersectRoughPatch(Ray ray, inout HitRecord bestHit, float3 center, float halfSize, int matID) {
    float minY = center.y + _PaperHeightMin;
    float maxY = center.y + _PaperHeightMax;

    float3 bmin = float3(center.x - halfSize, minY, center.z - halfSize);
    float3 bmax = float3(center.x + halfSize, maxY, center.z + halfSize);
    float3 invD = 1.0f / ray.direction;
    float3 t0 = (bmin - ray.origin) * invD;
    float3 t1 = (bmax - ray.origin) * invD;
    float3 tsm = min(t0, t1);
    float3 tbg = max(t0, t1);
    float tEnter = max(max(tsm.x, tsm.y), max(tsm.z, T_EPS));
    float tExit  = min(min(tbg.x, tbg.y), tbg.z);
    if (tEnter >= tExit || tEnter > bestHit.t) return;

    const int STEPS = 64;
    float dt = (tExit - tEnter) / (float)STEPS;
    float tPrev = tEnter;
    float3 pPrev = ray.origin + tPrev * ray.direction;
    float hPrev = pPrev.y - (center.y + SurfaceHeight(pPrev.xz - center.xz));

    [loop]
    for (int s = 1; s <= STEPS; s++) {
        float tCur = tEnter + dt * s;
        float3 pCur = ray.origin + tCur * ray.direction;
        float hCur = pCur.y - (center.y + SurfaceHeight(pCur.xz - center.xz));

        if (hPrev > 0.0f && hCur <= 0.0f) {
            float tLo = tPrev, tHi = tCur;
            [unroll]
            for (int b = 0; b < 5; b++) {
                float tMid = 0.5f * (tLo + tHi);
                float3 pm = ray.origin + tMid * ray.direction;
                float hm = pm.y - (center.y + SurfaceHeight(pm.xz - center.xz));
                if (hm > 0.0f) tLo = tMid; else tHi = tMid;
            }
            float tHit = 0.5f * (tLo + tHi);

            if (tHit < bestHit.t) {
                float3 pos = ray.origin + tHit * ray.direction;
                float2 q = pos.xz - center.xz;
                float e = _PaperTexel * 0.5f;   // 14_0: slope measured over half a map texel
                float h0 = SurfaceHeight(q);
                float hx = SurfaceHeight(q + float2(e, 0)) - h0;
                float hz = SurfaceHeight(q + float2(0, e)) - h0;
                bestHit.didIntersect = true;
                bestHit.t = tHit;
                bestHit.position = pos;
                bestHit.normal = normalize(float3(-hx, e, -hz));
                bestHit.materialID = matID;
            }
            return;
        }
        tPrev = tCur;
        hPrev = hCur;
    }
}

// 30_0: share of light the ink lets through on ONE pass (1 on bare paper). Ink is crossed twice (in and out), so two passes
// give the 20_0 mark reflectance: paper x f x f = mark reflectance.
float InkPass(float3 pos) {
    return sqrt(saturate(SurfaceReflectance(pos) / max(_PaperReflectance, 1e-4f)));
}

// 24_0: matte (cosine-weighted) random direction around the normal N
float3 CosineDir(float3 N, inout uint rng) {
    float u1 = NextRandom(rng);
    float ph = 6.2831853f * NextRandom(rng);
    float sr = sqrt(u1);
    float3 T = normalize(abs(N.y) < 0.9f ? cross(N, float3(0, 1, 0)) : cross(N, float3(1, 0, 0)));
    float3 B = cross(N, T);
    return normalize(T * (sr * cos(ph)) + B * (sr * sin(ph)) + N * sqrt(1.0f - u1));
}


// =====================================================================================================================
// 33_0: BEAUTY RENDERER (main view only). Everything above this line is the 32_0 code, unchanged: the sensor kernels
// (CSSensor4 / 8 / 16) and every hit test are the same, so the sensor image and all physics results are the same.
// What is new below:
//   - CSMain: a path tracer in linear RGB. Every object has a physical material (base color, metallic, roughness)
//     and keeps bouncing light. Lights: the LED, up to 3 soft studio lights (sampled directly, with shadow rays),
//     and an environment (your HDRI, or a built-in studio).
//   - CSFinal: exposure, white balance and the tone curve (AgX, ACES or Reinhard).
//   Not in this version (later phases): rounded geometry, depth of field, bloom, denoiser.
// =====================================================================================================================
#define PI33 3.14159265f
// 34_0 phase 5: geometry
float  _RealGeo34;                   // 1 = rounded case shell, LED body and pins (exact ray tests)
float  _LedRound34;                  // LED body edge radius (units)
float  _PinRound34;                  // pin edge radius, share of the pin thickness

// 42_0: sensor package at datasheet size (PMW3320DB-TYDU / ADNS-2620 outline), main view and focus only (units)
float4 _Pkg42;      // x = 1 on, y = body bottom (lid), z = body top, w = edge rounding radius
float4 _PkgBody42;  // x, z = body center, y = half size along X (across the pin rows), w = half size along Z (along the rows)
float4 _PkgBoss42;  // x, z = aperture center (lens axis), y = boss bottom, w = boss radius
float4 _PkgHole42;  // x = clear optical path radius, y = top of the hole (the die)
float4 _PkgPin42;   // x = leg width, y = metal thickness, z = shoulder width, w = offset between the two rows
float4 _PkgPin42b;  // x = shoulder height (metal center), y = lead tip height, z = outer half span at the shoulder, w = pitch

// 43_0: HDNS-2100 lens part (one clear polycarbonate piece), main view and focus only (units)
float4 _LP43a;      // x = 1 on, y = reference plane (flange bottom), z = flange top, w = housing top (the sensor lid rests here)
float4 _LP43b;      // x, y = lens axis x, z; z = flange center z; w = flange radius
float4 _LP43c;      // x = half distance between the flange flats (along x), y = housing top half width (x), z = top half length (z), w = side slope (run / rise)
float4 _LP43d;      // x = housing wall, y = radius of the hole for the sensor boss, z = light pipe half width (x), w = light exit bottom
float4 _LP43e;      // x, y = light exit z range (world), z = light pipe top, w = unused
float4 _LP43P[5];   // light pipe side faces: xyz = outward normal, w = d (inside: dot(n, p) <= d)
float4 _LP43Box0;   // bounding box min
float4 _LP43Box1;   // bounding box max
float4 _LPA45;      // 45_0 lens A plate: x = plate bottom, y = plate top, z = half size of the lens hole, w = plate half width (x)
float4 _LPB45;      // 45_0 lens A plate: x = plate half length (z)
float  _ShowPcb34;                   // 1 = circuit board above the chip
float4 _PcbCenter;
float4 _PcbHalf;
float  _FocusDist;                   // distance of the sharp plane along the camera forward (units)
RWStructuredBuffer<float> _FocusBuf; // [0] = autofocus distance, found once per frame by CSFocus
// 36_0 movable light
float  _MoveLightOn;                 // 1 = on
float4 _MoveLightPos;                // xyz = center (units), w = ball radius (units)
float  _MoveLightVisible;            // 1 = the camera sees the lamp itself
int    _MoveLightType;               // 37_0: 0 = glowing ball, 1 = spot, 2 = directional
float4 _SpotDir;                     // 37_0: xyz = aim (unit, from the light toward the scene), w = cos(outer half angle)
int    _StudioCount;
float4 _StudioPos[3];                // center
float4 _StudioN[3];                  // unit normal, toward the scene
float4 _StudioU[3];                  // xyz = unit edge direction, w = half size
float4 _StudioV[3];
#define NOISE38_SLOPE_RMS 0.6247f   // rms of d/dx of NoiseD38 at unit frequency (measured over 2 million points)

struct Mat33 {
    float3 base;       // base color
    float  metallic;   // 0 = plastic / ceramic, 1 = metal
    float  rough;      // 0 = mirror, 1 = matte
    float  spec;       // 1 = normal plastic reflection (4 %), 0 = none
    float3 emission;
    float3 n;          // shading normal
    float  nk;         // 38_0: 0 = reflection from base / spec, 1 = gold, 2 = silicon (measured complex index)
    float  medium;     // 38_0: index of the medium in front of the surface (1 = air, the epoxy index under the LED epoxy)
    float  ledGlow;    // 38_0: light given off = ledGlow x LED spectrum
    float3 nkN;        // 38_0: n of gold / silicon at the 3 wavelengths, relative to the medium (set by PrepNk38)
    float3 nkK;        // 38_0: k, the same
};

float Lum33(float3 c) { return dot(c, float3(0.2126f, 0.7152f, 0.0722f)); }

// ---------- 34_0 phase 5: real rounded geometry ----------
// Exact ray / rounded box test (after I. Quilez). ro, rd in box space; size = half size of the inner (sharp) box,
// rad = edge radius. Returns t > 0 on a hit, -1 on a miss, -2 when the ray starts inside the rounded box.
// Worked out from the point where the ray enters the bounding box, so the small radius keeps its precision.
float RoundBox34(float3 ro, float3 rd, float3 size, float rad) {
    rd += float3(abs(rd.x) < 1e-7f ? 1e-7f : 0.0f, abs(rd.y) < 1e-7f ? 1e-7f : 0.0f, abs(rd.z) < 1e-7f ? 1e-7f : 0.0f);
    float3 qd = abs(ro) - size;
    float sd = length(max(qd, 0.0f)) + min(max(qd.x, max(qd.y, qd.z)), 0.0f) - rad;
    if (sd < 0.0f) return -2.0f;
    float3 ext = size + rad;
    float3 m = 1.0f / rd;
    float3 n = m * ro;
    float3 k = abs(m) * ext;
    float3 t1 = -n - k, t2 = -n + k;
    float tN = max(max(max(t1.x, t1.y), t1.z), 0.0f);
    float tF = min(min(t2.x, t2.y), t2.z);
    if (tN > tF) return -1.0f;
    float3 pos = ro + tN * rd;
    float3 s = pos >= 0.0f ? 1.0f : -1.0f;
    float3 o = pos * s;
    float3 r = rd * s;
    float3 f = o - size;
    f = max(f.xyz, f.yzx);
    if (min(min(f.x, f.y), f.z) < 0.0f) return tN > 0.0f ? tN : -1.0f;   // flat face part
    float3 oc = o - size;
    float3 dd = r * r, oo = oc * oc, od = oc * r;
    float ra2 = rad * rad;
    float t = 1e20f;
    { float b = od.x + od.y + od.z; float c = oo.x + oo.y + oo.z - ra2; float h = b * b - c; if (h > 0.0f) t = max(-b - sqrt(h), 0.0f); }
    { float a = dd.y + dd.z; float b = od.y + od.z; float c = oo.y + oo.z - ra2; float h = b * b - a * c;
      if (h > 0.0f) { h = (-b - sqrt(h)) / a; if (h >= 0.0f && h < t && abs(o.x + r.x * h) < size.x) t = h; } }
    { float a = dd.z + dd.x; float b = od.z + od.x; float c = oo.z + oo.x - ra2; float h = b * b - a * c;
      if (h > 0.0f) { h = (-b - sqrt(h)) / a; if (h >= 0.0f && h < t && abs(o.y + r.y * h) < size.y) t = h; } }
    { float a = dd.x + dd.y; float b = od.x + od.y; float c = oo.x + oo.y - ra2; float h = b * b - a * c;
      if (h > 0.0f) { h = (-b - sqrt(h)) / a; if (h >= 0.0f && h < t && abs(o.z + r.z * h) < size.z) t = h; } }
    return t > 1e19f ? -1.0f : tN + t;
}

float3 RoundBoxNormal34(float3 p, float3 size) {
    float3 s = p >= 0.0f ? 1.0f : -1.0f;
    return s * normalize(max(abs(p) - size, 1e-9f));
}

// Axis-aligned rounded box in the scene
void IntersectRoundAABB34(Ray ray, inout HitRecord hit, float3 bmin, float3 bmax, float rad, int matID) {
    float3 c = 0.5f * (bmin + bmax), h = 0.5f * (bmax - bmin);
    rad = min(rad, 0.49f * min(h.x, min(h.y, h.z)));
    float t = RoundBox34(ray.origin - c, ray.direction, h - rad, rad);
    if (t <= T_EPS || t >= hit.t) return;
    hit.didIntersect = true;
    hit.t = t;
    hit.position = ray.origin + t * ray.direction;
    hit.normal = RoundBoxNormal34(hit.position - c, h - rad);
    hit.materialID = matID;
}

// LED body with rounded edges (same frame and window rule as IntersectLedBox)
void IntersectLedRound34(Ray ray, inout HitRecord hit) {
    float3 c = _LedBodyWin - _LedBodyAim * _LedHalf.y;
    float3 o = ray.origin - c;
    float3 lo = float3(dot(o, _LedAxisL), dot(o, _LedBodyAim), dot(o, _LedBodyAxisW));
    float3 ld = float3(dot(ray.direction, _LedAxisL), dot(ray.direction, _LedBodyAim), dot(ray.direction, _LedBodyAxisW));
    float rad = min(_LedRound34, 0.45f * min(_LedHalf.x, min(_LedHalf.y, _LedHalf.z)));
    float t = RoundBox34(lo, ld, _LedHalf - rad, rad);
    if (t <= T_EPS || t >= hit.t) return;
    float3 lp = lo + t * ld;
    float3 n = RoundBoxNormal34(lp, _LedHalf - rad);
    hit.didIntersect = true;
    hit.t = t;
    hit.position = ray.origin + t * ray.direction;
    hit.normal = n.x * _LedAxisL + n.y * _LedBodyAim + n.z * _LedBodyAxisW;
    hit.materialID = (n.y > 0.5f && dot(lp.xz, lp.xz) < _LedWindowRadius * _LedWindowRadius) ? 4 : 17;
}

// Gold pins with rounded edges (same layout as IntersectCasePins)
void IntersectCasePins34(Ray ray, inout HitRecord bestHit, int matID) {
    float3 c = _HousingCenter;
    float hw = _HousingSize.x;
    float w = _PinSize.x, t = _PinSize.y, rise = _PinSize.w;
    float L = max(_PinSize.z, t);
    float ye = _PinPlace.x, p = _PinPlace.y, yt = _PinPlace.z;
    float rad = _PinRound34 * 0.5f * min(t, w);
    float zHalf = 1.5f * p + 0.65f * w;
    [loop] for (int s = 0; s < 2; s++) {
        float sg = s == 0 ? -1.0f : 1.0f;
        float xa = c.x + sg * hw, xb = c.x + sg * (hw + L);
        float xc = c.x + sg * (hw + L - t);
        float bt0, bt1; float3 bn;
        if (!BoxSlab(ray, float3(min(xa, xb), ye, c.z - zHalf), float3(max(xa, xb), yt + rise, c.z + zHalf), bt0, bt1, bn)) continue;
        if (bt0 >= bestHit.t) continue;
        [loop] for (int k = 0; k < 4; k++) {
            float zc = c.z + ((float)k - 1.5f) * p;
            IntersectRoundAABB34(ray, bestHit, float3(min(xa, xb) - sg * rad, ye, zc - 0.65f * w), float3(max(xa, xb) - sg * rad, ye + t, zc + 0.65f * w), rad, matID);
            IntersectRoundAABB34(ray, bestHit, float3(min(xc, xb), ye, zc - 0.5f * w), float3(max(xc, xb), yt + rise, zc + 0.5f * w), rad, matID);
        }
    }
}

// 42_0: round aperture boss under the body (datasheet: dia 4.12, 1.40 below the body) with the clear optical path
// (dia 0.70) through it, up to the die. Outer wall, bottom ring, and the hole wall seen from inside the hole.
void IntersectBoss42(Ray ray, inout HitRecord hit, int mat) {
    float2 c = _PkgBoss42.xz;
    float R = _PkgBoss42.w, rh = _PkgHole42.x;
    float y0 = _PkgBoss42.y, y1 = _Pkg42.y, yh = max(_PkgHole42.y, y1);
    float3 o = ray.origin, d = ray.direction;
    if (abs(d.y) > 1e-8f) {   // bottom ring
        float t = (y0 - o.y) / d.y;
        if (t > T_EPS && t < hit.t) {
            float2 q = o.xz + t * d.xz - c;
            float r2 = dot(q, q);
            if (r2 <= R * R && r2 >= rh * rh) {
                hit.didIntersect = true; hit.t = t; hit.position = o + t * d;
                hit.normal = float3(0.0f, -1.0f, 0.0f); hit.materialID = mat;
            }
        }
    }
    float2 oc = o.xz - c;
    float a = dot(d.xz, d.xz);
    if (a < 1e-12f) return;
    float b = dot(oc, d.xz);
    {   // outer wall, from outside
        float cc = dot(oc, oc) - R * R;
        float h = b * b - a * cc;
        if (h > 0.0f) {
            float t = (-b - sqrt(h)) / a;
            float y = o.y + t * d.y;
            if (t > T_EPS && t < hit.t && y >= y0 && y <= y1) {
                hit.didIntersect = true; hit.t = t; hit.position = o + t * d;
                hit.normal = float3((hit.position.x - c.x) / R, 0.0f, (hit.position.z - c.y) / R); hit.materialID = mat;
            }
        }
    }
    {   // hole wall, from inside the hole (far root), from the boss bottom up to the die
        float cc = dot(oc, oc) - rh * rh;
        float h = b * b - a * cc;
        if (h > 0.0f) {
            float t = (-b + sqrt(h)) / a;
            float y = o.y + t * d.y;
            if (t > T_EPS && t < hit.t && y >= y0 && y <= yh) {
                hit.didIntersect = true; hit.t = t; hit.position = o + t * d;
                hit.normal = float3(-(hit.position.x - c.x) / rh, 0.0f, -(hit.position.z - c.y) / rh); hit.materialID = mat;
            }
        }
    }
}

// 42_0: the molded body (rounded box), open only where the clear optical path goes in; plus the boss.
void IntersectPackage42(Ray ray, inout HitRecord hit, int caseMat, bool bodyOn) {
    if (bodyOn) {
        HitRecord tmp = hit;
        tmp.didIntersect = false;
        float3 bmin = float3(_PkgBody42.x - _PkgBody42.y, _Pkg42.y, _PkgBody42.z - _PkgBody42.w);
        float3 bmax = float3(_PkgBody42.x + _PkgBody42.y, _Pkg42.z, _PkgBody42.z + _PkgBody42.w);
        IntersectRoundAABB34(ray, tmp, bmin, bmax, _Pkg42.w, caseMat == 19 ? 22 : caseMat);
        if (tmp.didIntersect) {
            float2 q = tmp.position.xz - _PkgBoss42.xz;
            if (!(tmp.normal.y < -0.5f && dot(q, q) < _PkgHole42.x * _PkgHole42.x)) hit = tmp;
        }
    }
    IntersectBoss42(ray, hit, caseMat);
}

// 42_0: 8 leads, 4 on each long side, the two rows offset along Z; each lead leaves the body as a wider shoulder,
// bends 90 degrees and runs down (toward the board and the paper) to its tip.
void IntersectPins42(Ray ray, inout HitRecord hit, int mat) {
    float cx = _PkgBody42.x, cz = _PkgBody42.z, hw = _PkgBody42.y;
    float lw = _PkgPin42.x, th = _PkgPin42.y, sw = _PkgPin42.z, st = _PkgPin42.w;
    float ys = _PkgPin42b.x, yt = _PkgPin42b.y, xo = _PkgPin42b.z, p = _PkgPin42b.w;
    float rad = _PinRound34 * 0.5f * min(th, lw);
    float zHalf = 1.5f * p + 0.5f * st + 0.5f * max(sw, lw);
    [loop] for (int s = 0; s < 2; s++) {
        float sg = s == 0 ? -1.0f : 1.0f;
        float xa = cx + sg * hw, xb = cx + sg * xo, xc = cx + sg * (xo - th);
        float bt0, bt1; float3 bn;
        if (!BoxSlab(ray, float3(min(xa, xb), yt, cz - zHalf), float3(max(xa, xb), ys + 0.5f * th, cz + zHalf), bt0, bt1, bn)) continue;
        if (bt0 >= hit.t) continue;
        float zs = cz + sg * 0.5f * st;
        [loop] for (int k = 0; k < 4; k++) {
            float zc = zs + ((float)k - 1.5f) * p;
            IntersectRoundAABB34(ray, hit, float3(min(xa, xb), ys - 0.5f * th, zc - 0.5f * sw), float3(max(xa, xb), ys + 0.5f * th, zc + 0.5f * sw), rad, mat);
            IntersectRoundAABB34(ray, hit, float3(min(xc, xb), yt, zc - 0.5f * lw), float3(max(xc, xb), ys + 0.5f * th, zc + 0.5f * lw), rad, mat);
        }
    }
}

// ---------- 43_0: HDNS-2100 lens part ----------
// Each piece is a convex shape: the ray's [enter, exit] interval from its faces (planes and vertical cylinders).
// Solid = (flange OR housing) minus (cavity OR boss hole), plus the light pipe and the light exit.
void Clip43(float3 n, float dd, float3 o, float3 d, inout float t0, inout float t1, inout float3 n0, inout float3 n1) {
    float den = dot(n, d), num = dd - dot(n, o);
    if (abs(den) < 1e-12f) { if (num < 0.0f) { t0 = 1e30f; t1 = -1e30f; } return; }
    float t = num / den;
    if (den < 0.0f) { if (t > t0) { t0 = t; n0 = n; } }
    else            { if (t < t1) { t1 = t; n1 = n; } }
}

void CylY43(float2 c, float r, float3 o, float3 d, inout float t0, inout float t1, inout float3 n0, inout float3 n1) {
    float2 oc = o.xz - c;
    float a = dot(d.xz, d.xz);
    if (a < 1e-14f) { if (dot(oc, oc) > r * r) { t0 = 1e30f; t1 = -1e30f; } return; }
    float b = dot(oc, d.xz), h = b * b - a * (dot(oc, oc) - r * r);
    if (h <= 0.0f) { t0 = 1e30f; t1 = -1e30f; return; }
    h = sqrt(h);
    float ta = (-b - h) / a, tb = (-b + h) / a;
    if (ta > t0) { t0 = ta; float2 q = oc + ta * d.xz; n0 = float3(q.x, 0.0f, q.y) / r; }
    if (tb < t1) { t1 = tb; float2 q = oc + tb * d.xz; n1 = float3(q.x, 0.0f, q.y) / r; }
}

// Truncated pyramid: top face at y1 (half sizes hv along x, hu along z), sides sloping out by s per unit of height
void Frustum43(float3 o, float3 d, float cx, float cz, float hv, float hu, float y0, float y1, float s,
               out float t0, out float t1, out float3 n0, out float3 n1) {
    t0 = -1e30f; t1 = 1e30f; n0 = float3(0.0f, 0.0f, 0.0f); n1 = n0;
    float k = rsqrt(1.0f + s * s);
    Clip43(float3(0.0f, 1.0f, 0.0f), y1, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, -1.0f, 0.0f), -y0, o, d, t0, t1, n0, n1);
    Clip43(float3(1.0f, s, 0.0f) * k, (cx + hv + s * y1) * k, o, d, t0, t1, n0, n1);
    Clip43(float3(-1.0f, s, 0.0f) * k, (-cx + hv + s * y1) * k, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, s, 1.0f) * k, (cz + hu + s * y1) * k, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, s, -1.0f) * k, (-cz + hu + s * y1) * k, o, d, t0, t1, n0, n1);
}

// ---------- 45_0: lens A (blueprint concept A) ----------
// The HDNS-2100 housing without its flange: a hollow 45-degree housing from the reference plane up to the sensor lid, a light
// pipe solid down to the light exit, the exit joined to the pipe by a column, and a molded lens plate around the lens.
// Each piece is a convex interval along the ray. 0 housing, 1 cavity (open underneath), 2 hole in the top wall,
// 3 light pipe, 4 light exit with its column, 5 lens plate, 6 square hole in the lens plate (the lens rim).
// Solid = (housing minus cavity minus hole) or pipe or exit or (plate minus its hole).
bool Member45(float t, float2 iv[7]) {
    bool inH = t > iv[0].x && t < iv[0].y, inB = t > iv[1].x && t < iv[1].y, inC = t > iv[2].x && t < iv[2].y;
    bool inP = t > iv[3].x && t < iv[3].y, inE = t > iv[4].x && t < iv[4].y;
    bool inQ = t > iv[5].x && t < iv[5].y, inQh = t > iv[6].x && t < iv[6].y;
    return (inH && !inB && !inC) || inP || inE || (inQ && !inQh);
}

// An axis-aligned box given by its center c and half sizes h
void Box45(float3 o, float3 d, float3 c, float3 h, inout float t0, inout float t1, inout float3 n0, inout float3 n1) {
    Clip43(float3(1.0f, 0.0f, 0.0f), c.x + h.x, o, d, t0, t1, n0, n1);
    Clip43(float3(-1.0f, 0.0f, 0.0f), -(c.x - h.x), o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, 1.0f, 0.0f), c.y + h.y, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, -1.0f, 0.0f), -(c.y - h.y), o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, 0.0f, 1.0f), c.z + h.z, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, 0.0f, -1.0f), -(c.z - h.z), o, d, t0, t1, n0, n1);
}

void IntersectLensA45(Ray ray, inout HitRecord hit, int mat) {
    float bt0, bt1; float3 bn;
    if (!BoxSlab(ray, _LP43Box0.xyz, _LP43Box1.xyz, bt0, bt1, bn)) return;
    if (bt0 >= hit.t || bt1 <= T_EPS) return;
    float3 o = ray.origin, d = ray.direction;
    float ax = _LP43b.x, az = _LP43b.y;
    float yR = _LP43a.y, yT = _LP43a.w;
    float w = _LP43d.x, s = _LP43c.w, hv = _LP43c.y, hu = _LP43c.z, hp = _LP43d.z;
    float2 iv[7]; float3 na[7], nb[7];
    float t0, t1; float3 n0, n1;

    // 0 housing, 1 cavity: the cavity reaches below the reference plane, so the housing is open underneath
    Frustum43(o, d, ax, az, hv, hu, yR, yT, s, t0, t1, n0, n1);
    iv[0] = float2(t0, t1); na[0] = n0; nb[0] = n1;
    Frustum43(o, d, ax, az, hv - w, hu - w, yR - w, yT - w, s, t0, t1, n0, n1);
    iv[1] = float2(t0, t1); na[1] = n0; nb[1] = n1;
    // 2 hole through the top wall for the sensor's boss
    t0 = -1e30f; t1 = 1e30f; n0 = float3(0.0f, 0.0f, 0.0f); n1 = n0;
    Clip43(float3(0.0f, 1.0f, 0.0f), yT + w, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, -1.0f, 0.0f), -(yT - 2.0f * w), o, d, t0, t1, n0, n1);
    CylY43(float2(ax, az), _LP43d.y, o, d, t0, t1, n0, n1);
    iv[2] = float2(t0, t1); na[2] = n0; nb[2] = n1;
    // 3 light pipe: its outline planes, and the pipe width across
    t0 = -1e30f; t1 = 1e30f; n0 = float3(0.0f, 0.0f, 0.0f); n1 = n0;
    Clip43(float3(1.0f, 0.0f, 0.0f), ax + hp, o, d, t0, t1, n0, n1);
    Clip43(float3(-1.0f, 0.0f, 0.0f), -(ax - hp), o, d, t0, t1, n0, n1);
    [loop] for (int k = 0; k < 5; k++) Clip43(_LP43P[k].xyz, _LP43P[k].w, o, d, t0, t1, n0, n1);
    iv[3] = float2(t0, t1); na[3] = n0; nb[3] = n1;
    // 4 light exit and its column: from the exit bottom up to the housing top
    t0 = -1e30f; t1 = 1e30f; n0 = float3(0.0f, 0.0f, 0.0f); n1 = n0;
    Clip43(float3(1.0f, 0.0f, 0.0f), ax + hp, o, d, t0, t1, n0, n1);
    Clip43(float3(-1.0f, 0.0f, 0.0f), -(ax - hp), o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, 0.0f, 1.0f), _LP43e.y, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, 0.0f, -1.0f), -_LP43e.x, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, 1.0f, 0.0f), yT, o, d, t0, t1, n0, n1);
    Clip43(float3(0.0f, -1.0f, 0.0f), -_LP43d.w, o, d, t0, t1, n0, n1);
    iv[4] = float2(t0, t1); na[4] = n0; nb[4] = n1;
    // 5 lens plate, 6 its square hole around the lens rim (the hole is taller than the plate, so only the plate's faces show)
    float m0 = _LPA45.x, m1 = _LPA45.y, rL = _LPA45.z, qx = _LPA45.w, qz = _LPB45.x;
    float ym = 0.5f * (m0 + m1), hy = 0.5f * (m1 - m0);
    t0 = -1e30f; t1 = 1e30f; n0 = float3(0.0f, 0.0f, 0.0f); n1 = n0;
    Box45(o, d, float3(ax, ym, az), float3(qx, hy, qz), t0, t1, n0, n1);
    iv[5] = float2(t0, t1); na[5] = n0; nb[5] = n1;
    t0 = -1e30f; t1 = 1e30f; n0 = float3(0.0f, 0.0f, 0.0f); n1 = n0;
    Box45(o, d, float3(ax, ym, az), float3(rL, hy + 1.0f, rL), t0, t1, n0, n1);
    iv[6] = float2(t0, t1); na[6] = n0; nb[6] = n1;

    float best = hit.t;
    float3 bnorm = float3(0.0f, 1.0f, 0.0f);
    bool found = false;
    [loop] for (int i = 0; i < 7; i++) {
        [loop] for (int e = 0; e < 2; e++) {
            float t = e == 0 ? iv[i].x : iv[i].y;
            if (iv[i].x >= iv[i].y || t <= T_EPS || t >= best) continue;
            float dt = max(1e-6f, 1e-6f * t);
            if (Member45(t - dt, iv) == Member45(t + dt, iv)) continue;   // not a surface of the solid
            best = t;
            found = true;
            float3 n = e == 0 ? na[i] : nb[i];
            bnorm = (i == 1 || i == 2 || i == 6) ? -n : n;   // cavity, boss hole and plate hole face into empty space
        }
    }
    if (!found) return;
    hit.didIntersect = true;
    hit.t = best;
    hit.position = o + best * d;
    hit.normal = bnorm;
    hit.materialID = mat;
}

// Sensor case: from outside, the rounded outer shell; through the open bottom (and the open top when the top face is
// hidden), or for rays that start inside, the 32_0 walls, floor and pinhole.
void IntersectCase34(Ray ray, inout HitRecord hit, int caseMat, bool floorOn, bool wallsOn, bool topOn) {
    float3 c = _HousingCenter;
    float hw = _HousingSize.x, hd = _HousingSize.z;
    float yw = min(_HousingWallBottom, c.y);
    float yTop = topOn ? _PinPlace.z + 2.0f * T_EPS : c.y + _HousingSize.y;
    float rad = min(_CaseBevel, 0.45f * min(min(hw, hd), 0.5f * (yTop - yw)));
    bool sharp = true;
    if (wallsOn && rad > 1e-6f) {
        float3 hc = float3(c.x, 0.5f * (yw + yTop), c.z);
        float3 hh = float3(hw, 0.5f * (yTop - yw), hd);
        float th = RoundBox34(ray.origin - hc, ray.direction, hh - rad, rad);
        if (th > T_EPS) {
            float3 q = ray.origin + th * ray.direction;
            float3 nq = RoundBoxNormal34(q - hc, hh - rad);
            float w = _HousingWall;
            bool inner = abs(q.x - c.x) < hw - w && abs(q.z - c.z) < hd - w;
            bool open = inner && ((nq.y < -0.5f) || (!topOn && nq.y > 0.5f));
            if (!open) {
                sharp = false;
                if (th < hit.t) {
                    hit.didIntersect = true;
                    hit.t = th;
                    hit.position = q;
                    hit.normal = nq;
                    hit.materialID = caseMat == 19 ? 22 : caseMat;
                }
            }
        }
        else if (th > -1.5f) sharp = false;   // misses the case
    }
    if (sharp) {
        IntersectHousingParts(ray, hit, caseMat, floorOn, wallsOn);
        if (topOn) IntersectCaseTop(ray, hit, caseMat);
    }
}

void IntersectOpticsMV34(Ray ray, inout HitRecord hit, float3 lensCenter) {
    if (_RealGeo34 < 0.5f) { IntersectOpticsMV(ray, hit, lensCenter); return; }
    if (ShowObj(11)) IntersectSensorPlane(ray, hit, _SensorCenter, _SensorHalfSize.x, _SensorHalfSize.y, 10);
    if (ShowObj(5))  IntersectLensCaps(ray, hit, lensCenter, 12);
    if (_LP43a.x > 0.5f) { if (ShowObj(6)) IntersectLensA45(ray, hit, 12); }   // 43_0: the HDNS-2100 part replaces the holder plate
    else if (ShowObj(6))  IntersectLensHolder(ray, hit, 12, 14);
    if (_Pkg42.x > 0.5f) IntersectPackage42(ray, hit, ShowObj(19) ? 19 : 14, ShowObj(8) && ShowObj(18));   // 42_0
    else IntersectCase34(ray, hit, ShowObj(19) ? 19 : 14, ShowObj(7), ShowObj(8), ShowObj(18));
    if (ShowObj(9))  IntersectChipGlass(ray, hit, 12);
    if (ShowObj(10)) IntersectChipDie(ray, hit, 18);
    if (ShowObj(17)) { if (_Pkg42.x > 0.5f) IntersectPins42(ray, hit, 20); else IntersectCasePins34(ray, hit, 20); }
}

void IntersectLed34(Ray ray, inout HitRecord hit) {
    if (_RealGeo34 > 0.5f) IntersectLedRound34(ray, hit); else IntersectLedBox(ray, hit);
}

// 37_0: front of the spot lamp: a glowing lens (material 41) in a dark rim (material 42), facing the aim
void IntersectSpotLamp37(Ray ray, inout HitRecord hit) {
    float3 A = _SpotDir.xyz;
    float denom = dot(A, ray.direction);
    if (abs(denom) < 1e-6f) return;
    float t = dot(_MoveLightPos.xyz - ray.origin, A) / denom;
    if (t <= T_EPS || t >= hit.t) return;
    float3 q = ray.origin + t * ray.direction;
    float r2 = dot(q - _MoveLightPos.xyz, q - _MoveLightPos.xyz);
    float r = _MoveLightPos.w;
    if (r2 > 2.56f * r * r) return;
    hit.didIntersect = true;
    hit.t = t;
    hit.position = q;
    hit.normal = A;
    hit.materialID = r2 <= r * r ? 41 : 42;
}

// ---------- scene ----------
void IntersectStudio33(Ray ray, inout HitRecord hit) {
    [loop] for (int i = 0; i < _StudioCount; i++) {
        float3 n = _StudioN[i].xyz;
        float denom = dot(n, ray.direction);
        if (denom > -1e-6f) continue;   // lit side only
        float t = dot(_StudioPos[i].xyz - ray.origin, n) / denom;
        if (t <= T_EPS || t >= hit.t) continue;
        float3 rel = ray.origin + t * ray.direction - _StudioPos[i].xyz;
        if (abs(dot(rel, _StudioU[i].xyz)) > _StudioU[i].w || abs(dot(rel, _StudioV[i].xyz)) > _StudioV[i].w) continue;
        hit.didIntersect = true;
        hit.t = t;
        hit.position = ray.origin + t * ray.direction;
        hit.normal = n;
        hit.materialID = 30 + i;
    }
}

// All main-view objects. realPaper = follow the fiber height map (camera rays and rays through the optics);
// otherwise the paper is a flat sheet at its mean height (bounce rays: much faster, looks the same).
void SceneHit33(Ray ray, inout HitRecord hit, float3 lensCenter, bool realPaper, bool paperOn, bool lightsVisible) {
    if (ShowObj(2)) IntersectPlane(ray, hit, float3(0.0f, -1.5f * MM_TO_UNIT, 0.0f), float3(0.0f, 1.0f, 0.0f), 2);
    {
        HitRecord ledHit = hit;
        IntersectLed34(ray, ledHit);
        if (ShowObj(20) && ShowObj(3) && ledHit.materialID == 4) ledHit.materialID = 17;   // real LED look: the window is clear epoxy
        if (ledHit.t < hit.t && ((ledHit.materialID == 17 && ShowObj(3)) || (ledHit.materialID == 4 && ShowObj(4)))) hit = ledHit;
    }
    IntersectOpticsMV34(ray, hit, lensCenter);
    if (_ShowPcb34 > 0.5f) IntersectHousingBox(ray, hit, _PcbCenter.xyz - _PcbHalf.xyz, _PcbCenter.xyz + _PcbHalf.xyz, 21);
    if (paperOn && ShowObj(0)) {
        if (realPaper) IntersectRoughPatch(ray, hit, _PatchCenter, _PatchHalfSize, 9);
        else if (ray.direction.y < -1e-6f) {
            float t = (_PatchCenter.y - ray.origin.y) / ray.direction.y;
            if (t > T_EPS && t < hit.t) {
                float3 p = ray.origin + t * ray.direction;
                if (abs(p.x - _PatchCenter.x) <= _PatchHalfSize && abs(p.z - _PatchCenter.z) <= _PatchHalfSize) {
                    hit.didIntersect = true; hit.t = t; hit.position = p; hit.normal = float3(0.0f, 1.0f, 0.0f); hit.materialID = 9;
                }
            }
        }
    }
    if (lightsVisible) IntersectStudio33(ray, hit);
    if (_MoveLightOn > 0.5f && (lightsVisible || _MoveLightVisible > 0.5f)) {   // 36_0 / 37_0: the lamp itself
        if (_MoveLightType == 0) IntersectSphere(ray, hit, _MoveLightPos.xyz, _MoveLightPos.w, 40);
        else if (_MoveLightType == 1) IntersectSpotLamp37(ray, hit);
    }
}

float3 CamDir33(float2 uv) {
    float4 clip = float4(uv.x * 2.0f - 1.0f, uv.y * 2.0f - 1.0f, 0.0f, 1.0f);
    float4 v = mul(_CameraInverseProjection, clip);
    v /= v.w;
    return normalize(mul(_CameraToWorld, float4(v.xyz, 0.0f)).xyz);
}
