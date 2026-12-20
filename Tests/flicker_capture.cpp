// Full-resolution frame-by-frame flicker & disappearing-object detector via DXGI Desktop Duplication.
// Captures every presented frame (including DLSS-G / FSR-FG interpolated frames) on a monitor
// resolved by EDID name (e.g. MO34WQC2) or GDI device name, computes a 64x32 GPU tile grid of
// RGB/luma/log-luma/variance/edge-energy over 100% of pixels (HDR scRGB & SDR safe), detects:
//   - whole_world_flicker (global or >=35% screen luminance/color bounce, 1-frame or 2-frame)
//   - sky_bg_flicker (upper-half sky/background sudden bounce, 1-frame or 2-frame)
//   - large_region_flicker (connected region >=24 tiles luminance/color bounce)
//   - object_disappear (connected region >=6 tiles with color+edge rebound)
//   - alternating_object (connected region >=4 tiles with A-B-A-B oscillation)
// Saves full-resolution before/during/after BMP frames from a GPU ring buffer on every trigger,
// and supports offline analysis (--analyze-tiles) and live synthetic validation (--synthetic-test).
//
// Build (x64 Native Tools / vcvars64):
//   cl /O2 /EHsc /W3 /std:c++17 flicker_capture.cpp /Fe:flicker_capture.exe d3d11.lib dxgi.lib d3dcompiler.lib user32.lib

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_5.h>
#include <d3dcompiler.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "d3dcompiler.lib")
#pragma comment(lib, "user32.lib")

namespace fs = std::filesystem;

static constexpr int GRID_W = 64;
static constexpr int GRID_H = 32;
static constexpr int NUM_TILES = GRID_W * GRID_H;
static constexpr int RING_SIZE = 10;
static constexpr int STAT_RING = 4;

struct TileStat {
    float meanR;
    float meanG;
    float meanB;
    float meanLuma;
    float meanLogLuma;
    float varLuma;
    float edgeEnergy;
    float brightFrac;
};
static_assert(sizeof(TileStat) == 32, "TileStat must match HLSL 32 bytes");

struct FrameRecord {
    uint32_t frameIdx = 0;
    double wallMs = 0.0;
    uint32_t accum = 0;
    uint32_t dxgiFormat = 0;
    uint32_t width = 0;
    uint32_t height = 0;
    int ringSlot = -1;
    std::vector<TileStat> tiles;
};

struct FlickerEvent {
    uint32_t eventId = 0;
    std::string kind;
    uint32_t frameIdx = 0;       // middle frame of flicker
    double wallMs = 0.0;
    uint32_t accum = 0;
    int durationFrames = 1;      // 1, 2, or 4 (alternating)
    int tileCount = 0;
    float globalRebLuma = 0.0f;
    float globalRebLog = 0.0f;
    float maxTileRebRgb = 0.0f;
    float maxTileRebEdge = 0.0f;
    int tx0 = 0, ty0 = 0, tx1 = 0, ty1 = 0;
    int px0 = 0, py0 = 0, px1 = 0, py1 = 0;
    std::string dumpPrefix;
};

struct DetectorConfig {
    float wholeGlobalLuma = 0.035f;
    float wholeGlobalLog = 0.12f;
    float wholeTileFrac = 0.35f;
    float tileLumaThresh = 0.055f;
    float tileRgbThresh = 0.075f;
    float skyUpperFrac = 0.08f;
    int skyMinCluster = 16;
    int largeRegionMinTiles = 24;
    float regionLumaThresh = 0.06f;
    float regionRgbThresh = 0.085f;
    int objectMinTiles = 6;
    float objectRgbThresh = 0.09f;
    float objectEdgeThresh = 0.022f;
    float objectLumaThresh = 0.085f;
    int altMinTiles = 4;
    float altRgbThresh = 0.065f;
    float sceneCutMaxDiff = 0.14f;
    float reboundRatio = 1.25f;
};

static const char* kComputeShaderHLSL = R"(
Texture2D<float4> SrcTex : register(t0);
RWTexture2D<unorm float4> DstRing : register(u0);
struct TileStat {
    float meanR;
    float meanG;
    float meanB;
    float meanLuma;
    float meanLogLuma;
    float varLuma;
    float edgeEnergy;
    float brightFrac;
};
RWStructuredBuffer<TileStat> OutTiles : register(u1);

cbuffer Params : register(b0) {
    uint SrcWidth;
    uint SrcHeight;
    uint FormatMode; // 0 = UNORM sRGB/8-10bit, 1 = HDR scRGB float16
    float SdrWhiteScale; // e.g. 200 / 80 = 2.5 for scRGB
};

float3 NormalizeColor(float3 c) {
    if (FormatMode == 1) {
        // scRGB linear where 1.0 = 80 nits, SdrWhiteScale = SDR white in scRGB units.
        // Normalize by SDR white and apply smooth shoulder above 1.0 so bright HDR skies never clip flat.
        float3 lin = max(c, float3(0.0, 0.0, 0.0)) / max(SdrWhiteScale, 0.5);
        // Reinhard-like soft compression only above 0.85, preserving SDR [0..0.85] linearly
        float3 mapped = lin / (1.0 + max(lin - 0.85, 0.0) * 0.35);
        mapped = saturate(mapped);
        return pow(mapped, 1.0 / 2.2);
    }
    return saturate(c);
}

float Luma(float3 srgb) {
    return dot(srgb, float3(0.2126, 0.7152, 0.0722));
}

groupshared float gsR[256];
groupshared float gsG[256];
groupshared float gsB[256];
groupshared float gsY[256];
groupshared float gsY2[256];
groupshared float gsLogY[256];
groupshared float gsEdge[256];
groupshared float gsBright[256];
groupshared float gsCount[256];

[numthreads(16, 16, 1)]
void CSMain(uint3 gid : SV_GroupID, uint3 gtid : SV_GroupThreadID, uint gidx : SV_GroupIndex) {
    uint x0 = (gid.x * SrcWidth) / 64;
    uint x1 = ((gid.x + 1) * SrcWidth) / 64;
    uint y0 = (gid.y * SrcHeight) / 32;
    uint y1 = ((gid.y + 1) * SrcHeight) / 32;

    float sR = 0.0, sG = 0.0, sB = 0.0, sY = 0.0, sY2 = 0.0, sLog = 0.0, sEdge = 0.0, sBright = 0.0, cnt = 0.0;

    for (uint y = y0 + gtid.y; y < y1; y += 16) {
        for (uint x = x0 + gtid.x; x < x1; x += 16) {
            float3 c = NormalizeColor(SrcTex.Load(int3(x, y, 0)).rgb);
            DstRing[uint2(x, y)] = float4(c, 1.0);
            float yv = Luma(c);
            sR += c.r;
            sG += c.g;
            sB += c.b;
            sY += yv;
            sY2 += yv * yv;
            sLog += log2(yv + 0.005);
            if (yv > 0.75) sBright += 1.0;

            uint xr = min(x + 1, SrcWidth - 1);
            uint yd = min(y + 1, SrcHeight - 1);
            float yr = Luma(NormalizeColor(SrcTex.Load(int3(xr, y, 0)).rgb));
            float ydn = Luma(NormalizeColor(SrcTex.Load(int3(x, yd, 0)).rgb));
            sEdge += abs(yv - yr) + abs(yv - ydn);
            cnt += 1.0;
        }
    }

    gsR[gidx] = sR;
    gsG[gidx] = sG;
    gsB[gidx] = sB;
    gsY[gidx] = sY;
    gsY2[gidx] = sY2;
    gsLogY[gidx] = sLog;
    gsEdge[gidx] = sEdge;
    gsBright[gidx] = sBright;
    gsCount[gidx] = cnt;
    GroupMemoryBarrierWithGroupSync();

    for (uint stride = 128; stride > 0; stride >>= 1) {
        if (gidx < stride) {
            gsR[gidx] += gsR[gidx + stride];
            gsG[gidx] += gsG[gidx + stride];
            gsB[gidx] += gsB[gidx + stride];
            gsY[gidx] += gsY[gidx + stride];
            gsY2[gidx] += gsY2[gidx + stride];
            gsLogY[gidx] += gsLogY[gidx + stride];
            gsEdge[gidx] += gsEdge[gidx + stride];
            gsBright[gidx] += gsBright[gidx + stride];
            gsCount[gidx] += gsCount[gidx + stride];
        }
        GroupMemoryBarrierWithGroupSync();
    }

    if (gidx == 0) {
        float inv = 1.0 / max(gsCount[0], 1.0);
        float my = gsY[0] * inv;
        float var = max(0.0, gsY2[0] * inv - my * my);
        TileStat ts;
        ts.meanR = gsR[0] * inv;
        ts.meanG = gsG[0] * inv;
        ts.meanB = gsB[0] * inv;
        ts.meanLuma = my;
        ts.meanLogLuma = gsLogY[0] * inv;
        ts.varLuma = var;
        ts.edgeEnergy = gsEdge[0] * inv;
        ts.brightFrac = gsBright[0] * inv;
        OutTiles[gid.y * 64 + gid.x] = ts;
    }
}
)";

// Resolve physical monitor EDID name (e.g. "MO34WQC2") to GDI source name (e.g. "\\.\DISPLAY3")
// and read its SDR white level in scRGB units (sdrNits / 80.0).
struct ResolvedDisplay {
    std::wstring gdiName;
    double refreshHz = 0.0;
    uint32_t targetId = 0;
    float sdrWhiteScale = 2.5f; // fallback 200 nits
};

static bool ResolveDisplay(const std::string& monitorQuery, ResolvedDisplay& out) {
    UINT32 numPaths = 0, numModes = 0;
    std::vector<DISPLAYCONFIG_PATH_INFO> paths;
    std::vector<DISPLAYCONFIG_MODE_INFO> modes;
    LONG rc = ERROR_SUCCESS;
    for (int attempt = 0; attempt < 4; ++attempt) {
        rc = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &numPaths, &numModes);
        if (rc != ERROR_SUCCESS) return false;
        paths.resize(numPaths);
        modes.resize(numModes);
        rc = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &numPaths, paths.data(), &numModes, modes.data(), nullptr);
        if (rc != ERROR_INSUFFICIENT_BUFFER) break;
    }
    if (rc != ERROR_SUCCESS) return false;

    std::wstring wquery(monitorQuery.begin(), monitorQuery.end());
    bool isGdi = (monitorQuery.rfind("\\\\.\\", 0) == 0);

    for (UINT32 i = 0; i < numPaths; ++i) {
        const auto& p = paths[i];
        DISPLAYCONFIG_TARGET_DEVICE_NAME tname{};
        tname.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
        tname.header.size = sizeof(tname);
        tname.header.adapterId = p.targetInfo.adapterId;
        tname.header.id = p.targetInfo.id;
        if (DisplayConfigGetDeviceInfo(&tname.header) != ERROR_SUCCESS) continue;

        DISPLAYCONFIG_SOURCE_DEVICE_NAME sname{};
        sname.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
        sname.header.size = sizeof(sname);
        sname.header.adapterId = p.sourceInfo.adapterId;
        sname.header.id = p.sourceInfo.id;
        if (DisplayConfigGetDeviceInfo(&sname.header) != ERROR_SUCCESS) continue;

        std::wstring friendly = tname.monitorFriendlyDeviceName;
        std::wstring gdi = sname.viewGdiDeviceName;
        bool match = false;
        if (isGdi) {
            match = (_wcsicmp(gdi.c_str(), wquery.c_str()) == 0);
        } else {
            match = (friendly.find(wquery) != std::wstring::npos);
        }
        if (!match) continue;

        out.gdiName = gdi;
        out.targetId = p.targetInfo.id;
        if (p.targetInfo.refreshRate.Denominator > 0) {
            out.refreshHz = double(p.targetInfo.refreshRate.Numerator) / double(p.targetInfo.refreshRate.Denominator);
        }
        // Query SDR white level (DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL = 11)
        struct SdrWhiteLevel {
            DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            ULONG SDRWhiteLevel;
        } sdr{};
        sdr.header.type = static_cast<DISPLAYCONFIG_DEVICE_INFO_TYPE>(11);
        sdr.header.size = sizeof(sdr);
        sdr.header.adapterId = p.targetInfo.adapterId;
        sdr.header.id = p.targetInfo.id;
        if (DisplayConfigGetDeviceInfo(&sdr.header) == ERROR_SUCCESS && sdr.SDRWhiteLevel >= 1000) {
            // SDRWhiteLevel is in units of 80 / 1000 nits -> SDRWhiteLevel / 1000.0 is the scRGB scale!
            out.sdrWhiteScale = float(sdr.SDRWhiteLevel) / 1000.0f;
        }
        return true;
    }
    return false;
}

static inline float RgbDist(const TileStat& a, const TileStat& b) {
    float dr = a.meanR - b.meanR;
    float dg = a.meanG - b.meanG;
    float db = a.meanB - b.meanB;
    return std::sqrt(dr * dr + dg * dg + db * db) * 0.57735027f; // normalized to [0,1]
}

struct ComponentInfo {
    int count = 0;
    int tx0 = GRID_W, ty0 = GRID_H, tx1 = 0, ty1 = 0;
    float maxRgb = 0.0f;
    float maxEdge = 0.0f;
};

static ComponentInfo FindLargestComponent(const std::vector<uint8_t>& mask,
                                          const std::vector<float>& rebRgb,
                                          const std::vector<float>& rebEdge,
                                          int yLimit = GRID_H) {
    std::vector<uint8_t> vis(NUM_TILES, 0);
    ComponentInfo best;
    std::vector<int> q;
    q.reserve(256);
    for (int y = 0; y < yLimit; ++y) {
        for (int x = 0; x < GRID_W; ++x) {
            int idx = y * GRID_W + x;
            if (!mask[idx] || vis[idx]) continue;
            ComponentInfo cur;
            q.clear();
            q.push_back(idx);
            vis[idx] = 1;
            size_t head = 0;
            while (head < q.size()) {
                int u = q[head++];
                int ux = u % GRID_W, uy = u / GRID_W;
                cur.count++;
                cur.tx0 = std::min(cur.tx0, ux);
                cur.ty0 = std::min(cur.ty0, uy);
                cur.tx1 = std::max(cur.tx1, ux + 1);
                cur.ty1 = std::max(cur.ty1, uy + 1);
                cur.maxRgb = std::max(cur.maxRgb, rebRgb[u]);
                cur.maxEdge = std::max(cur.maxEdge, rebEdge[u]);
                const int dx[4] = {-1, 1, 0, 0};
                const int dy[4] = {0, 0, -1, 1};
                for (int d = 0; d < 4; ++d) {
                    int nx = ux + dx[d], ny = uy + dy[d];
                    if (nx < 0 || nx >= GRID_W || ny < 0 || ny >= yLimit) continue;
                    int ni = ny * GRID_W + nx;
                    if (mask[ni] && !vis[ni]) {
                        vis[ni] = 1;
                        q.push_back(ni);
                    }
                }
            }
            if (cur.count > best.count) best = cur;
        }
    }
    return best;
}

static void ComputeFrameGlobals(const std::vector<TileStat>& tiles, float& meanY, float& meanLog) {
    double sy = 0.0, sl = 0.0;
    for (const auto& t : tiles) {
        sy += t.meanLuma;
        sl += t.meanLogLuma;
    }
    meanY = float(sy / tiles.size());
    meanLog = float(sl / tiles.size());
}

static inline float MinNeighborRgbDist(const std::vector<TileStat>& tiles, const TileStat& target,
                                       int tx, int ty, int rx = 3, int ry = 2) {
    float best = 1e9f;
    const int x0 = std::max(0, tx - rx);
    const int x1 = std::min(GRID_W - 1, tx + rx);
    const int y0 = std::max(0, ty - ry);
    const int y1 = std::min(GRID_H - 1, ty + ry);
    for (int y = y0; y <= y1; ++y) {
        for (int x = x0; x <= x1; ++x) {
            float d = RgbDist(target, tiles[y * GRID_W + x]);
            if (d < best) best = d;
        }
    }
    return best;
}

static bool DetectFlicker1Frame(const FrameRecord& a, const FrameRecord& m, const FrameRecord& b,
                                const DetectorConfig& cfg, FlickerEvent& outEv) {
    float yA, lA, yM, lM, yB, lB;
    ComputeFrameGlobals(a.tiles, yA, lA);
    ComputeFrameGlobals(m.tiles, yM, lM);
    ComputeFrameGlobals(b.tiles, yB, lB);

    // Ignore hard scene cuts (e.g. menu open/close) where a and b do not match
    if (std::fabs(yB - yA) > cfg.sceneCutMaxDiff) return false;
    // Also check average per-tile RGB diff between a and b
    double sumAbRgb = 0.0;
    for (int i = 0; i < NUM_TILES; ++i) sumAbRgb += RgbDist(a.tiles[i], b.tiles[i]);
    if (sumAbRgb / NUM_TILES > cfg.sceneCutMaxDiff) return false;

    float d1y = yM - yA, d2y = yB - yM;
    float gRebY = 0.0f;
    if (d1y * d2y < 0.0f) {
        gRebY = std::max(0.0f, std::min(std::fabs(d1y), std::fabs(d2y)) - cfg.reboundRatio * std::fabs(yB - yA));
    }
    float d1l = lM - lA, d2l = lB - lM;
    float gRebLog = 0.0f;
    if (d1l * d2l < 0.0f) {
        gRebLog = std::max(0.0f, std::min(std::fabs(d1l), std::fabs(d2l)) - cfg.reboundRatio * std::fabs(lB - lA));
    }

    std::vector<float> rebY(NUM_TILES, 0.0f), rebRgb(NUM_TILES, 0.0f), rebEdge(NUM_TILES, 0.0f);
    std::vector<uint8_t> maskWhole(NUM_TILES, 0), maskSky(NUM_TILES, 0), maskRegion(NUM_TILES, 0), maskObj(NUM_TILES, 0);
    int wholeCnt = 0, upperCnt = 0;
    float maxRgb = 0.0f, maxEdge = 0.0f;
    const int upperRows = 14; // top 43.75% of screen

    for (int i = 0; i < NUM_TILES; ++i) {
        const auto& ta = a.tiles[i];
        const auto& tm = m.tiles[i];
        const auto& tb = b.tiles[i];

        float ty1 = tm.meanLuma - ta.meanLuma;
        float ty2 = tb.meanLuma - tm.meanLuma;
        float ry = 0.0f;
        if (ty1 * ty2 < 0.0f) {
            ry = std::max(0.0f, std::min(std::fabs(ty1), std::fabs(ty2)) - cfg.reboundRatio * std::fabs(tb.meanLuma - ta.meanLuma));
        }
        float rrgb = std::max(0.0f, std::min(RgbDist(tm, ta), RgbDist(tb, tm)) - cfg.reboundRatio * RgbDist(tb, ta));
        // Motion-translation invariance: reject thin foreground objects smoothly panning across a tile
        // (e.g. a tree trunk or flying car moving across a tile in 1 frame at 55 FPS).
        // A true flicker either introduces a novel flash color at m not present nearby in a/b,
        // OR causes a persistent feature at a&b to vanish from the entire neighborhood of m.
        if (rrgb >= cfg.tileRgbThresh * 0.75f || ry >= cfg.tileLumaThresh * 0.75f) {
            int tx = i % GRID_W, ty = i / GRID_W;
            float flashNov = std::min(MinNeighborRgbDist(a.tiles, tm, tx, ty, 3, 2),
                                      MinNeighborRgbDist(b.tiles, tm, tx, ty, 3, 2));
            TileStat midAB{(ta.meanR + tb.meanR) * 0.5f, (ta.meanG + tb.meanG) * 0.5f, (ta.meanB + tb.meanB) * 0.5f,
                           (ta.meanLuma + tb.meanLuma) * 0.5f, 0, 0, 0, 0};
            float vanishNov = MinNeighborRgbDist(m.tiles, midAB, tx, ty, 3, 2);
            float nov = std::max(flashNov, vanishNov);
            if (nov < rrgb) rrgb = nov;
            if (nov < ry) ry = nov;
        }
        float te1 = tm.edgeEnergy - ta.edgeEnergy;
        float te2 = tb.edgeEnergy - tm.edgeEnergy;
        float redge = 0.0f;
        if (te1 * te2 < 0.0f) {
            redge = std::max(0.0f, std::min(std::fabs(te1), std::fabs(te2)) - cfg.reboundRatio * std::fabs(tb.edgeEnergy - ta.edgeEnergy));
        }

        rebY[i] = ry;
        rebRgb[i] = rrgb;
        rebEdge[i] = redge;
        maxRgb = std::max(maxRgb, rrgb);
        maxEdge = std::max(maxEdge, redge);

        if (ry >= cfg.tileLumaThresh || rrgb >= cfg.tileRgbThresh) {
            maskWhole[i] = 1;
            wholeCnt++;
            int ty = i / GRID_W;
            if (ty < upperRows) {
                maskSky[i] = 1;
                upperCnt++;
            }
        }
        if (ry >= cfg.regionLumaThresh || rrgb >= cfg.regionRgbThresh) {
            maskRegion[i] = 1;
        }
        if ((rrgb >= cfg.objectRgbThresh && (redge >= cfg.objectEdgeThresh || ry >= cfg.objectLumaThresh)) ||
            (redge >= cfg.objectEdgeThresh * 1.8f && rrgb >= cfg.tileRgbThresh * 0.8f)) {
            maskObj[i] = 1;
        }
    }

    auto fillEvent = [&](const std::string& kind, int cnt, const ComponentInfo& comp) {
        outEv = FlickerEvent{};
        outEv.kind = kind;
        outEv.frameIdx = m.frameIdx;
        outEv.wallMs = m.wallMs;
        outEv.accum = m.accum;
        outEv.durationFrames = 1;
        outEv.tileCount = cnt;
        outEv.globalRebLuma = gRebY;
        outEv.globalRebLog = gRebLog;
        outEv.maxTileRebRgb = comp.count > 0 ? comp.maxRgb : maxRgb;
        outEv.maxTileRebEdge = comp.count > 0 ? comp.maxEdge : maxEdge;
        outEv.tx0 = comp.count > 0 ? comp.tx0 : 0;
        outEv.ty0 = comp.count > 0 ? comp.ty0 : 0;
        outEv.tx1 = comp.count > 0 ? comp.tx1 : GRID_W;
        outEv.ty1 = comp.count > 0 ? comp.ty1 : GRID_H;
        outEv.px0 = (outEv.tx0 * int(m.width)) / GRID_W;
        outEv.py0 = (outEv.ty0 * int(m.height)) / GRID_H;
        outEv.px1 = (outEv.tx1 * int(m.width)) / GRID_W;
        outEv.py1 = (outEv.ty1 * int(m.height)) / GRID_H;
    };

    // 1. Sky-only vs Whole-world flicker
    ComponentInfo skyComp = FindLargestComponent(maskSky, rebRgb, rebEdge, upperRows);
    if (wholeCnt >= 16 && float(upperCnt) >= float(wholeCnt) * 0.85f &&
        (float(upperCnt) / float(upperRows * GRID_W) >= cfg.skyUpperFrac || skyComp.count >= cfg.skyMinCluster)) {
        fillEvent("sky_bg_flicker", std::max(upperCnt, skyComp.count), skyComp);
        return true;
    }
    if (((gRebY >= cfg.wholeGlobalLuma || gRebLog >= cfg.wholeGlobalLog) && wholeCnt >= 32) ||
        float(wholeCnt) / NUM_TILES >= cfg.wholeTileFrac) {
        ComponentInfo all{wholeCnt, 0, 0, GRID_W, GRID_H, maxRgb, maxEdge};
        fillEvent("whole_world_flicker", std::max(wholeCnt, 1), all);
        return true;
    }

    // 2. Sky / background flicker (upper region)
    if (float(upperCnt) / float(upperRows * GRID_W) >= cfg.skyUpperFrac || skyComp.count >= cfg.skyMinCluster) {
        fillEvent("sky_bg_flicker", std::max(upperCnt, skyComp.count), skyComp);
        return true;
    }

    // 3. Localized object disappearing/popping (strong edge+color drop on bounded object) vs large region flicker
    ComponentInfo objComp = FindLargestComponent(maskObj, rebRgb, rebEdge);
    if (objComp.count >= cfg.objectMinTiles && objComp.count < 120 && objComp.maxEdge >= cfg.objectEdgeThresh) {
        fillEvent("object_disappear", objComp.count, objComp);
        return true;
    }

    // 4. Large region flicker
    ComponentInfo regComp = FindLargestComponent(maskRegion, rebRgb, rebEdge);
    if (regComp.count >= cfg.largeRegionMinTiles) {
        fillEvent("large_region_flicker", regComp.count, regComp);
        return true;
    }

    // 5. Fallback localized object disappearing (luma/color driven)
    if (objComp.count >= cfg.objectMinTiles) {
        fillEvent("object_disappear", objComp.count, objComp);
        return true;
    }

    return false;
}

static bool DetectFlicker2FrameOrAlt(const FrameRecord& f0, const FrameRecord& f1,
                                     const FrameRecord& f2, const FrameRecord& f3,
                                     const DetectorConfig& cfg, FlickerEvent& outEv) {
    // Check A: alternating A-B-A-B (f0~=f2, f1~=f3, |f1-f0|, |f2-f1|, |f3-f2| large)
    std::vector<float> oscRgb(NUM_TILES, 0.0f), oscEdge(NUM_TILES, 0.0f);
    std::vector<uint8_t> maskAlt(NUM_TILES, 0);
    int altCnt = 0;
    for (int i = 0; i < NUM_TILES; ++i) {
        float d01 = RgbDist(f0.tiles[i], f1.tiles[i]);
        float d12 = RgbDist(f1.tiles[i], f2.tiles[i]);
        float d23 = RgbDist(f2.tiles[i], f3.tiles[i]);
        float d02 = RgbDist(f0.tiles[i], f2.tiles[i]);
        float d13 = RgbDist(f1.tiles[i], f3.tiles[i]);
        float osc = std::max(0.0f, std::min({d01, d12, d23}) - 1.5f * std::max(d02, d13));
        if (osc >= cfg.altRgbThresh) {
            int tx = i % GRID_W, ty = i / GRID_W;
            float nov1 = std::min(MinNeighborRgbDist(f0.tiles, f1.tiles[i], tx, ty, 3, 2),
                                  MinNeighborRgbDist(f2.tiles, f1.tiles[i], tx, ty, 3, 2));
            float nov2 = std::min(MinNeighborRgbDist(f1.tiles, f2.tiles[i], tx, ty, 3, 2),
                                  MinNeighborRgbDist(f3.tiles, f2.tiles[i], tx, ty, 3, 2));
            float nov = std::max(nov1, nov2);
            if (nov < osc) osc = nov;
        }
        oscRgb[i] = osc;
        float e01 = std::fabs(f0.tiles[i].edgeEnergy - f1.tiles[i].edgeEnergy);
        float e12 = std::fabs(f1.tiles[i].edgeEnergy - f2.tiles[i].edgeEnergy);
        float e23 = std::fabs(f2.tiles[i].edgeEnergy - f3.tiles[i].edgeEnergy);
        oscEdge[i] = std::min({e01, e12, e23});
        if (osc >= cfg.altRgbThresh) {
            maskAlt[i] = 1;
            altCnt++;
        }
    }
    ComponentInfo altComp = FindLargestComponent(maskAlt, oscRgb, oscEdge);
    if (altComp.count >= cfg.altMinTiles) {
        outEv = FlickerEvent{};
        outEv.kind = "alternating_object";
        outEv.frameIdx = f2.frameIdx;
        outEv.wallMs = f2.wallMs;
        outEv.accum = f2.accum;
        outEv.durationFrames = 4;
        outEv.tileCount = altComp.count;
        outEv.maxTileRebRgb = altComp.maxRgb;
        outEv.maxTileRebEdge = altComp.maxEdge;
        outEv.tx0 = altComp.tx0; outEv.ty0 = altComp.ty0;
        outEv.tx1 = altComp.tx1; outEv.ty1 = altComp.ty1;
        outEv.px0 = (outEv.tx0 * int(f2.width)) / GRID_W;
        outEv.py0 = (outEv.ty0 * int(f2.height)) / GRID_H;
        outEv.px1 = (outEv.tx1 * int(f2.width)) / GRID_W;
        outEv.py1 = (outEv.ty1 * int(f2.height)) / GRID_H;
        return true;
    }

    // Check B: 2-frame hold flicker (f0 ~= f3, while both f1 and f2 jumped away in same direction)
    float y0, l0, y1, l1, y2, l2, y3, l3;
    ComputeFrameGlobals(f0.tiles, y0, l0);
    ComputeFrameGlobals(f1.tiles, y1, l1);
    ComputeFrameGlobals(f2.tiles, y2, l2);
    ComputeFrameGlobals(f3.tiles, y3, l3);
    if (std::fabs(y3 - y0) > cfg.sceneCutMaxDiff) return false;
    double sum03 = 0.0;
    for (int i = 0; i < NUM_TILES; ++i) sum03 += RgbDist(f0.tiles[i], f3.tiles[i]);
    if (sum03 / NUM_TILES > cfg.sceneCutMaxDiff) return false;

    float gRebY = 0.0f;
    if ((y1 - y0) * (y2 - y0) > 0.0f && (y1 - y0) * (y3 - y2) < 0.0f) {
        float mdist = std::min({std::fabs(y1 - y0), std::fabs(y2 - y0), std::fabs(y1 - y3), std::fabs(y2 - y3)});
        gRebY = std::max(0.0f, mdist - cfg.reboundRatio * std::fabs(y3 - y0));
    }

    std::vector<float> rebRgb(NUM_TILES, 0.0f), rebEdge(NUM_TILES, 0.0f);
    std::vector<uint8_t> maskWhole(NUM_TILES, 0), maskRegion(NUM_TILES, 0), maskObj(NUM_TILES, 0);
    int wholeCnt = 0;
    float maxRgb = 0.0f, maxEdge = 0.0f;

    for (int i = 0; i < NUM_TILES; ++i) {
        float d03 = RgbDist(f0.tiles[i], f3.tiles[i]);
        float d12 = RgbDist(f1.tiles[i], f2.tiles[i]);
        float minJump = std::min({RgbDist(f1.tiles[i], f0.tiles[i]), RgbDist(f2.tiles[i], f0.tiles[i]),
                                  RgbDist(f1.tiles[i], f3.tiles[i]), RgbDist(f2.tiles[i], f3.tiles[i])});
        float rrgb = std::max(0.0f, minJump - cfg.reboundRatio * std::max(d03, d12 * 0.7f));
        float redge = 0.0f;
        float e10 = f1.tiles[i].edgeEnergy - f0.tiles[i].edgeEnergy;
        float e20 = f2.tiles[i].edgeEnergy - f0.tiles[i].edgeEnergy;
        float e32 = f3.tiles[i].edgeEnergy - f2.tiles[i].edgeEnergy;
        if (e10 * e20 > 0.0f && e10 * e32 < 0.0f) {
            redge = std::max(0.0f, std::min(std::fabs(e10), std::fabs(e20)) - cfg.reboundRatio * std::fabs(f3.tiles[i].edgeEnergy - f0.tiles[i].edgeEnergy));
        }
        rebRgb[i] = rrgb;
        rebEdge[i] = redge;
        maxRgb = std::max(maxRgb, rrgb);
        maxEdge = std::max(maxEdge, redge);
        if (rrgb >= cfg.tileRgbThresh) { maskWhole[i] = 1; wholeCnt++; }
        if (rrgb >= cfg.regionRgbThresh) maskRegion[i] = 1;
        if (rrgb >= cfg.objectRgbThresh && redge >= cfg.objectEdgeThresh) maskObj[i] = 1;
    }

    if (gRebY >= cfg.wholeGlobalLuma || float(wholeCnt) / NUM_TILES >= cfg.wholeTileFrac) {
        outEv = FlickerEvent{};
        outEv.kind = "whole_world_flicker_2f";
        outEv.frameIdx = f1.frameIdx;
        outEv.wallMs = f1.wallMs;
        outEv.accum = f1.accum;
        outEv.durationFrames = 2;
        outEv.tileCount = std::max(wholeCnt, 1);
        outEv.globalRebLuma = gRebY;
        outEv.maxTileRebRgb = maxRgb;
        outEv.maxTileRebEdge = maxEdge;
        outEv.tx0 = 0; outEv.ty0 = 0; outEv.tx1 = GRID_W; outEv.ty1 = GRID_H;
        outEv.px0 = 0; outEv.py0 = 0; outEv.px1 = int(f1.width); outEv.py1 = int(f1.height);
        return true;
    }
    ComponentInfo reg = FindLargestComponent(maskRegion, rebRgb, rebEdge);
    if (reg.count >= cfg.largeRegionMinTiles) {
        outEv = FlickerEvent{};
        outEv.kind = "large_region_flicker_2f";
        outEv.frameIdx = f1.frameIdx;
        outEv.wallMs = f1.wallMs;
        outEv.accum = f1.accum;
        outEv.durationFrames = 2;
        outEv.tileCount = reg.count;
        outEv.maxTileRebRgb = reg.maxRgb;
        outEv.maxTileRebEdge = reg.maxEdge;
        outEv.tx0 = reg.tx0; outEv.ty0 = reg.ty0; outEv.tx1 = reg.tx1; outEv.ty1 = reg.ty1;
        outEv.px0 = (outEv.tx0 * int(f1.width)) / GRID_W;
        outEv.py0 = (outEv.ty0 * int(f1.height)) / GRID_H;
        outEv.px1 = (outEv.tx1 * int(f1.width)) / GRID_W;
        outEv.py1 = (outEv.ty1 * int(f1.height)) / GRID_H;
        return true;
    }
    ComponentInfo obj = FindLargestComponent(maskObj, rebRgb, rebEdge);
    if (obj.count >= cfg.objectMinTiles) {
        outEv = FlickerEvent{};
        outEv.kind = "object_disappear_2f";
        outEv.frameIdx = f1.frameIdx;
        outEv.wallMs = f1.wallMs;
        outEv.accum = f1.accum;
        outEv.durationFrames = 2;
        outEv.tileCount = obj.count;
        outEv.maxTileRebRgb = obj.maxRgb;
        outEv.maxTileRebEdge = obj.maxEdge;
        outEv.tx0 = obj.tx0; outEv.ty0 = obj.ty0; outEv.tx1 = obj.tx1; outEv.ty1 = obj.ty1;
        outEv.px0 = (outEv.tx0 * int(f1.width)) / GRID_W;
        outEv.py0 = (outEv.ty0 * int(f1.height)) / GRID_H;
        outEv.px1 = (outEv.tx1 * int(f1.width)) / GRID_W;
        outEv.py1 = (outEv.ty1 * int(f1.height)) / GRID_H;
        return true;
    }
    return false;
}

static bool SaveRgba8AsBmp(const fs::path& path, const uint8_t* rgba, int w, int h, int rowPitch) {
    const int stride = ((w * 3) + 3) & ~3;
    const uint32_t imgSize = uint32_t(stride) * uint32_t(h);
    uint8_t hdr[54]{};
    hdr[0] = 'B'; hdr[1] = 'M';
    uint32_t fileSize = 54 + imgSize;
    std::memcpy(hdr + 2, &fileSize, 4);
    uint32_t off = 54;
    std::memcpy(hdr + 10, &off, 4);
    uint32_t biSize = 40;
    std::memcpy(hdr + 14, &biSize, 4);
    int32_t biW = w, biH = -h; // top-down
    std::memcpy(hdr + 18, &biW, 4);
    std::memcpy(hdr + 22, &biH, 4);
    uint16_t planes = 1, bpp = 24;
    std::memcpy(hdr + 26, &planes, 2);
    std::memcpy(hdr + 28, &bpp, 2);
    std::memcpy(hdr + 34, &imgSize, 4);

    FILE* fp = nullptr;
    if (_wfopen_s(&fp, path.wstring().c_str(), L"wb") != 0 || !fp) return false;
    std::fwrite(hdr, 1, 54, fp);
    std::vector<uint8_t> row(stride, 0);
    for (int y = 0; y < h; ++y) {
        const uint8_t* src = rgba + y * rowPitch;
        uint8_t* dst = row.data();
        for (int x = 0; x < w; ++x) {
            dst[0] = src[2]; // B
            dst[1] = src[1]; // G
            dst[2] = src[0]; // R
            src += 4;
            dst += 3;
        }
        std::fwrite(row.data(), 1, stride, fp);
    }
    std::fclose(fp);
    return true;
}

static bool DumpRingFrame(ID3D11Device* dev, ID3D11DeviceContext* ctx,
                          ID3D11Texture2D* ringTex, ID3D11Texture2D*& staging,
                          const fs::path& outPath) {
    if (!ringTex) return false;
    D3D11_TEXTURE2D_DESC td{};
    ringTex->GetDesc(&td);
    if (!staging) {
        D3D11_TEXTURE2D_DESC sd = td;
        sd.Usage = D3D11_USAGE_STAGING;
        sd.BindFlags = 0;
        sd.MiscFlags = 0;
        sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(dev->CreateTexture2D(&sd, nullptr, &staging))) return false;
    }
    ctx->CopyResource(staging, ringTex);
    D3D11_MAPPED_SUBRESOURCE map{};
    if (FAILED(ctx->Map(staging, 0, D3D11_MAP_READ, 0, &map))) return false;
    bool ok = SaveRgba8AsBmp(outPath, static_cast<const uint8_t*>(map.pData), int(td.Width), int(td.Height), int(map.RowPitch));
    ctx->Unmap(staging, 0);
    return ok;
}

// Offline analyzer for binary tiles.bin files (used by unit tests and post-hoc threshold sweeps)
struct BinaryHeader {
    char magic[8]; // "FLKTIL01"
    uint32_t gridW;
    uint32_t gridH;
    uint32_t width;
    uint32_t height;
};
struct BinaryFrameHeader {
    uint32_t frameIdx;
    uint32_t accum;
    uint32_t format;
    uint32_t reserved;
    double wallMs;
};

static int RunAnalyzeTiles(const fs::path& tilesPath, const fs::path& outDir) {
    FILE* fp = nullptr;
    if (_wfopen_s(&fp, tilesPath.wstring().c_str(), L"rb") != 0 || !fp) {
        std::fprintf(stderr, "Cannot open %s\n", tilesPath.string().c_str());
        return 2;
    }
    BinaryHeader bh{};
    if (std::fread(&bh, sizeof(bh), 1, fp) != 1 || std::memcmp(bh.magic, "FLKTIL01", 8) != 0) {
        std::fclose(fp);
        std::fprintf(stderr, "Invalid tiles header\n");
        return 3;
    }
    fs::create_directories(outDir);
    DetectorConfig cfg;
    std::deque<FrameRecord> hist;
    std::vector<FlickerEvent> events;
    uint32_t evId = 0;
    uint32_t totalFrames = 0;

    while (true) {
        BinaryFrameHeader fh{};
        if (std::fread(&fh, sizeof(fh), 1, fp) != 1) break;
        FrameRecord fr;
        fr.frameIdx = fh.frameIdx;
        fr.accum = fh.accum;
        fr.dxgiFormat = fh.format;
        fr.wallMs = fh.wallMs;
        fr.width = bh.width;
        fr.height = bh.height;
        fr.tiles.resize(NUM_TILES);
        if (std::fread(fr.tiles.data(), sizeof(TileStat), NUM_TILES, fp) != NUM_TILES) break;
        totalFrames++;
        hist.push_back(std::move(fr));
        if (hist.size() > 4) hist.pop_front();

        FlickerEvent ev;
        bool hit = false;
        if (hist.size() == 4) {
            // Check alternating A-B-A-B first (more specific than single-frame rebound)
            if (DetectFlicker2FrameOrAlt(hist[0], hist[1], hist[2], hist[3], cfg, ev) && ev.kind == "alternating_object") {
                hit = true;
            }
        }
        if (!hit && hist.size() >= 3) {
            hit = DetectFlicker1Frame(hist[hist.size() - 3], hist[hist.size() - 2], hist[hist.size() - 1], cfg, ev);
        }
        if (!hit && hist.size() == 4) {
            hit = DetectFlicker2FrameOrAlt(hist[0], hist[1], hist[2], hist[3], cfg, ev);
        }
        if (hit) {
            ev.eventId = ++evId;
            events.push_back(ev);
        }
    }
    std::fclose(fp);

    FILE* efp = nullptr;
    _wfopen_s(&efp, (outDir / "events.csv").wstring().c_str(), L"w");
    if (efp) {
        std::fprintf(efp, "event_id,kind,frame_idx,wall_ms,accum,duration_frames,tile_count,global_reb_luma,global_reb_log,max_reb_rgb,max_reb_edge,px0,py0,px1,py1,dump_prefix\n");
        for (const auto& e : events) {
            std::fprintf(efp, "%u,%s,%u,%.2f,%u,%d,%d,%.5f,%.5f,%.5f,%.5f,%d,%d,%d,%d,%s\n",
                         e.eventId, e.kind.c_str(), e.frameIdx, e.wallMs, e.accum, e.durationFrames,
                         e.tileCount, e.globalRebLuma, e.globalRebLog, e.maxTileRebRgb, e.maxTileRebEdge,
                         e.px0, e.py0, e.px1, e.py1, e.dumpPrefix.c_str());
        }
        std::fclose(efp);
    }
    std::printf("Analyzed %u frames, detected %zu flicker events\n", totalFrames, events.size());
    return 0;
}

int main(int argc, char** argv) {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

    std::string monitorQuery = "MO34WQC2";
    fs::path outDir = "flicker_out";
    fs::path stopFile;
    fs::path analyzeTilesPath;
    DWORD durationMs = 30000;
    int maxDumps = 25;
    double dumpCooldownMs = 1000.0;
    bool saveTilesBin = false;

    for (int i = 1; i < argc; ++i) {
        std::string arg = argv[i];
        if (arg == "--monitor" && i + 1 < argc) monitorQuery = argv[++i];
        else if (arg == "--out" && i + 1 < argc) outDir = argv[++i];
        else if (arg == "--duration" && i + 1 < argc) durationMs = static_cast<DWORD>(std::strtoul(argv[++i], nullptr, 10));
        else if (arg == "--stop-file" && i + 1 < argc) stopFile = argv[++i];
        else if (arg == "--max-dumps" && i + 1 < argc) maxDumps = std::atoi(argv[++i]);
        else if (arg == "--cooldown-ms" && i + 1 < argc) dumpCooldownMs = std::atof(argv[++i]);
        else if (arg == "--save-tiles") saveTilesBin = true;
        else if (arg == "--analyze-tiles" && i + 1 < argc) analyzeTilesPath = argv[++i];
        else if (arg == "--help") {
            std::printf("Usage: flicker_capture.exe [--monitor MO34WQC2|\\\\.\\DISPLAYn] [--out dir] [--duration ms] [--stop-file path] [--max-dumps N] [--save-tiles] [--analyze-tiles tiles.bin]\n");
            return 0;
        }
    }

    if (!analyzeTilesPath.empty()) {
        return RunAnalyzeTiles(analyzeTilesPath, outDir);
    }

    ResolvedDisplay disp;
    if (!ResolveDisplay(monitorQuery, disp)) {
        std::fprintf(stderr, "Failed to resolve active monitor '%s'\n", monitorQuery.c_str());
        return 4;
    }
    fs::create_directories(outDir);
    fs::path dumpsDir = outDir / "dumps";
    fs::create_directories(dumpsDir);

    IDXGIFactory1* factory = nullptr;
    if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void**>(&factory)))) {
        std::fprintf(stderr, "CreateDXGIFactory1 failed\n");
        return 5;
    }

    IDXGIAdapter1* chosenAdapter = nullptr;
    IDXGIOutput1* chosenOutput = nullptr;
    for (UINT ai = 0; ; ++ai) {
        IDXGIAdapter1* adapter = nullptr;
        if (factory->EnumAdapters1(ai, &adapter) == DXGI_ERROR_NOT_FOUND) break;
        for (UINT oi = 0; ; ++oi) {
            IDXGIOutput* out = nullptr;
            if (adapter->EnumOutputs(oi, &out) == DXGI_ERROR_NOT_FOUND) break;
            DXGI_OUTPUT_DESC d{};
            out->GetDesc(&d);
            if (_wcsicmp(d.DeviceName, disp.gdiName.c_str()) == 0) {
                out->QueryInterface(__uuidof(IDXGIOutput1), reinterpret_cast<void**>(&chosenOutput));
                chosenAdapter = adapter;
                chosenAdapter->AddRef();
                out->Release();
                break;
            }
            out->Release();
        }
        adapter->Release();
        if (chosenOutput) break;
    }
    factory->Release();
    if (!chosenOutput) {
        std::fprintf(stderr, "DXGI output not found for resolved monitor\n");
        return 6;
    }

    ID3D11Device* device = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    D3D_FEATURE_LEVEL fl{};
    HRESULT hr = D3D11CreateDevice(chosenAdapter, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0,
                                   nullptr, 0, D3D11_SDK_VERSION, &device, &fl, &ctx);
    chosenAdapter->Release();
    if (FAILED(hr)) {
        chosenOutput->Release();
        std::fprintf(stderr, "D3D11CreateDevice failed: 0x%08lx\n", hr);
        return 7;
    }

    // Compile compute shader
    ID3DBlob* csBlob = nullptr;
    ID3DBlob* errBlob = nullptr;
    hr = D3DCompile(kComputeShaderHLSL, std::strlen(kComputeShaderHLSL), "flicker_cs", nullptr, nullptr,
                    "CSMain", "cs_5_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &csBlob, &errBlob);
    if (FAILED(hr)) {
        if (errBlob) {
            std::fprintf(stderr, "Shader compile error: %s\n", static_cast<const char*>(errBlob->GetBufferPointer()));
            errBlob->Release();
        }
        chosenOutput->Release(); ctx->Release(); device->Release();
        return 8;
    }
    ID3D11ComputeShader* cs = nullptr;
    hr = device->CreateComputeShader(csBlob->GetBufferPointer(), csBlob->GetBufferSize(), nullptr, &cs);
    csBlob->Release();
    if (errBlob) errBlob->Release();
    if (FAILED(hr)) {
        chosenOutput->Release(); ctx->Release(); device->Release();
        return 9;
    }

    auto createDuplication = [&](IDXGIOutputDuplication** outDup) -> HRESULT {
        IDXGIOutput5* out5 = nullptr;
        HRESULT r = E_FAIL;
        if (SUCCEEDED(chosenOutput->QueryInterface(__uuidof(IDXGIOutput5), reinterpret_cast<void**>(&out5)))) {
            DXGI_FORMAT fmts[] = {
                DXGI_FORMAT_R16G16B16A16_FLOAT,
                DXGI_FORMAT_R10G10B10A2_UNORM,
                DXGI_FORMAT_B8G8R8A8_UNORM,
                DXGI_FORMAT_R8G8B8A8_UNORM
            };
            r = out5->DuplicateOutput1(device, 0, 4, fmts, outDup);
            out5->Release();
            if (FAILED(r)) r = chosenOutput->DuplicateOutput(device, outDup);
        } else {
            r = chosenOutput->DuplicateOutput(device, outDup);
        }
        return r;
    };

    IDXGIOutputDuplication* dup = nullptr;
    hr = createDuplication(&dup);
    if (FAILED(hr)) {
        cs->Release(); chosenOutput->Release(); ctx->Release(); device->Release();
        std::fprintf(stderr, "DuplicateOutput failed: 0x%08lx\n", hr);
        return 10;
    }

    DXGI_OUTDUPL_DESC dd{};
    dup->GetDesc(&dd);
    const UINT W = dd.ModeDesc.Width;
    const UINT H = dd.ModeDesc.Height;

    // Constant buffer
    struct CsParams { uint32_t w, h, mode; float sdrScale; };
    D3D11_BUFFER_DESC cbd{};
    cbd.ByteWidth = sizeof(CsParams);
    cbd.Usage = D3D11_USAGE_DYNAMIC;
    cbd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    cbd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    ID3D11Buffer* cb = nullptr;
    device->CreateBuffer(&cbd, nullptr, &cb);

    // Tile stats GPU UAV buffer + async staging ring
    D3D11_BUFFER_DESC sbd{};
    sbd.ByteWidth = NUM_TILES * sizeof(TileStat);
    sbd.Usage = D3D11_USAGE_DEFAULT;
    sbd.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
    sbd.MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;
    sbd.StructureByteStride = sizeof(TileStat);
    ID3D11Buffer* statGpu = nullptr;
    device->CreateBuffer(&sbd, nullptr, &statGpu);

    D3D11_UNORDERED_ACCESS_VIEW_DESC uavd{};
    uavd.Format = DXGI_FORMAT_UNKNOWN;
    uavd.ViewDimension = D3D11_UAV_DIMENSION_BUFFER;
    uavd.Buffer.NumElements = NUM_TILES;
    ID3D11UnorderedAccessView* statUav = nullptr;
    device->CreateUnorderedAccessView(statGpu, &uavd, &statUav);

    ID3D11Buffer* statStaging[STAT_RING]{};
    D3D11_BUFFER_DESC stbd{};
    stbd.ByteWidth = NUM_TILES * sizeof(TileStat);
    stbd.Usage = D3D11_USAGE_STAGING;
    stbd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    for (int i = 0; i < STAT_RING; ++i) device->CreateBuffer(&stbd, nullptr, &statStaging[i]);

    // Full-res tone-mapped RGBA8 ring buffer (10 frames)
    ID3D11Texture2D* ringTex[RING_SIZE]{};
    ID3D11UnorderedAccessView* ringUav[RING_SIZE]{};
    D3D11_TEXTURE2D_DESC rtd{};
    rtd.Width = W;
    rtd.Height = H;
    rtd.MipLevels = 1;
    rtd.ArraySize = 1;
    rtd.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    rtd.SampleDesc.Count = 1;
    rtd.Usage = D3D11_USAGE_DEFAULT;
    rtd.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
    for (int i = 0; i < RING_SIZE; ++i) {
        device->CreateTexture2D(&rtd, nullptr, &ringTex[i]);
        device->CreateUnorderedAccessView(ringTex[i], nullptr, &ringUav[i]);
    }
    ID3D11Texture2D* dumpStaging = nullptr;

    FILE* framesFp = nullptr;
    _wfopen_s(&framesFp, (outDir / "frames_capture.csv").wstring().c_str(), L"w");
    std::fprintf(framesFp, "frame,wall_ms,accum,fmt,mean_y,mean_r,mean_g,mean_b\n");

    FILE* eventsFp = nullptr;
    _wfopen_s(&eventsFp, (outDir / "events.csv").wstring().c_str(), L"w");
    std::fprintf(eventsFp, "event_id,kind,frame_idx,wall_ms,accum,duration_frames,tile_count,global_reb_luma,global_reb_log,max_reb_rgb,max_reb_edge,px0,py0,px1,py1,dump_prefix\n");

    FILE* tilesFp = nullptr;
    if (saveTilesBin) {
        _wfopen_s(&tilesFp, (outDir / "tiles.bin").wstring().c_str(), L"wb");
        BinaryHeader bh{};
        std::memcpy(bh.magic, "FLKTIL01", 8);
        bh.gridW = GRID_W; bh.gridH = GRID_H; bh.width = W; bh.height = H;
        std::fwrite(&bh, sizeof(bh), 1, tilesFp);
    }

    struct PendingReadback {
        uint32_t frameIdx = 0;
        double wallMs = 0.0;
        uint32_t accum = 0;
        uint32_t fmt = 0;
        int ringSlot = 0;
        int statSlot = 0;
    };
    std::deque<PendingReadback> pending;
    std::deque<FrameRecord> history;
    DetectorConfig cfg;

    LARGE_INTEGER freq, t0, now;
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&t0);

    uint32_t capturedFrames = 0;
    uint32_t accumEq1 = 0;
    uint32_t totalAccum = 0;
    uint32_t accessLostCount = 0;
    uint32_t eventCount = 0;
    uint32_t wholeCount = 0, skyCount = 0, regionCount = 0, objCount = 0, altCount = 0;
    int dumpsSaved = 0;
    double lastDumpMs = -1e9;
    uint32_t lastFormat = 0;

    auto processReadback = [&](const PendingReadback& pr) {
        D3D11_MAPPED_SUBRESOURCE map{};
        if (FAILED(ctx->Map(statStaging[pr.statSlot], 0, D3D11_MAP_READ, 0, &map))) return;
        FrameRecord fr;
        fr.frameIdx = pr.frameIdx;
        fr.wallMs = pr.wallMs;
        fr.accum = pr.accum;
        fr.dxgiFormat = pr.fmt;
        fr.width = W;
        fr.height = H;
        fr.ringSlot = pr.ringSlot;
        fr.tiles.resize(NUM_TILES);
        std::memcpy(fr.tiles.data(), map.pData, NUM_TILES * sizeof(TileStat));
        ctx->Unmap(statStaging[pr.statSlot], 0);

        double mY = 0, mR = 0, mG = 0, mB = 0;
        for (const auto& t : fr.tiles) { mY += t.meanLuma; mR += t.meanR; mG += t.meanG; mB += t.meanB; }
        mY /= NUM_TILES; mR /= NUM_TILES; mG /= NUM_TILES; mB /= NUM_TILES;
        std::fprintf(framesFp, "%u,%.2f,%u,%u,%.5f,%.5f,%.5f,%.5f\n",
                     fr.frameIdx, fr.wallMs, fr.accum, fr.dxgiFormat, mY, mR, mG, mB);

        if (tilesFp) {
            BinaryFrameHeader fh{fr.frameIdx, fr.accum, fr.dxgiFormat, 0, fr.wallMs};
            std::fwrite(&fh, sizeof(fh), 1, tilesFp);
            std::fwrite(fr.tiles.data(), sizeof(TileStat), NUM_TILES, tilesFp);
        }

        history.push_back(std::move(fr));
        if (history.size() > 4) history.pop_front();

        FlickerEvent ev;
        bool hit = false;
        if (history.size() == 4) {
            if (DetectFlicker2FrameOrAlt(history[0], history[1], history[2], history[3], cfg, ev) && ev.kind == "alternating_object") {
                hit = true;
            }
        }
        if (!hit && history.size() >= 3) {
            hit = DetectFlicker1Frame(history[history.size() - 3], history[history.size() - 2], history[history.size() - 1], cfg, ev);
        }
        if (!hit && history.size() == 4) {
            hit = DetectFlicker2FrameOrAlt(history[0], history[1], history[2], history[3], cfg, ev);
        }

        if (hit) {
            ev.eventId = ++eventCount;
            if (ev.kind.rfind("whole_world", 0) == 0) wholeCount++;
            else if (ev.kind.rfind("sky_bg", 0) == 0) skyCount++;
            else if (ev.kind.rfind("large_region", 0) == 0) regionCount++;
            else if (ev.kind.rfind("object_disappear", 0) == 0) objCount++;
            else if (ev.kind.rfind("alternating", 0) == 0) altCount++;

            if (dumpsSaved < maxDumps && (ev.wallMs - lastDumpMs >= dumpCooldownMs)) {
                char pfx[64];
                std::snprintf(pfx, sizeof(pfx), "ev_%04u_%s_f%u", ev.eventId, ev.kind.c_str(), ev.frameIdx);
                ev.dumpPrefix = pfx;
                size_t n = history.size();
                if (ev.durationFrames == 1 && n >= 3) {
                    DumpRingFrame(device, ctx, ringTex[history[n - 3].ringSlot], dumpStaging, dumpsDir / (std::string(pfx) + "_t-1_before.bmp"));
                    DumpRingFrame(device, ctx, ringTex[history[n - 2].ringSlot], dumpStaging, dumpsDir / (std::string(pfx) + "_t0_flicker.bmp"));
                    DumpRingFrame(device, ctx, ringTex[history[n - 1].ringSlot], dumpStaging, dumpsDir / (std::string(pfx) + "_t+1_after.bmp"));
                } else if (n == 4) {
                    DumpRingFrame(device, ctx, ringTex[history[0].ringSlot], dumpStaging, dumpsDir / (std::string(pfx) + "_f0.bmp"));
                    DumpRingFrame(device, ctx, ringTex[history[1].ringSlot], dumpStaging, dumpsDir / (std::string(pfx) + "_f1.bmp"));
                    DumpRingFrame(device, ctx, ringTex[history[2].ringSlot], dumpStaging, dumpsDir / (std::string(pfx) + "_f2.bmp"));
                    DumpRingFrame(device, ctx, ringTex[history[3].ringSlot], dumpStaging, dumpsDir / (std::string(pfx) + "_f3.bmp"));
                }
                dumpsSaved++;
                lastDumpMs = ev.wallMs;
            }

            std::fprintf(eventsFp, "%u,%s,%u,%.2f,%u,%d,%d,%.5f,%.5f,%.5f,%.5f,%d,%d,%d,%d,%s\n",
                         ev.eventId, ev.kind.c_str(), ev.frameIdx, ev.wallMs, ev.accum, ev.durationFrames,
                         ev.tileCount, ev.globalRebLuma, ev.globalRebLog, ev.maxTileRebRgb, ev.maxTileRebEdge,
                         ev.px0, ev.py0, ev.px1, ev.py1, ev.dumpPrefix.c_str());
            std::fflush(eventsFp);
        }
    };

    for (;;) {
        QueryPerformanceCounter(&now);
        double elapsedMs = (now.QuadPart - t0.QuadPart) * 1000.0 / freq.QuadPart;
        if (elapsedMs >= double(durationMs)) break;
        if (!stopFile.empty() && fs::exists(stopFile)) break;

        DXGI_OUTDUPL_FRAME_INFO fi{};
        IDXGIResource* res = nullptr;
        hr = dup->AcquireNextFrame(40, &fi, &res);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) continue;
        if (FAILED(hr)) {
            if (hr == DXGI_ERROR_ACCESS_LOST) {
                accessLostCount++;
                dup->Release();
                dup = nullptr;
                Sleep(100);
                if (FAILED(createDuplication(&dup))) break;
            }
            continue;
        }

        if (fi.AccumulatedFrames > 0 && res != nullptr) {
            ID3D11Texture2D* tex = nullptr;
            if (SUCCEEDED(res->QueryInterface(__uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&tex)))) {
                D3D11_TEXTURE2D_DESC td{};
                tex->GetDesc(&td);
                if (td.Width == W && td.Height == H) {
                    lastFormat = static_cast<uint32_t>(td.Format);
                    D3D11_SHADER_RESOURCE_VIEW_DESC srvd{};
                    srvd.Format = td.Format;
                    srvd.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
                    srvd.Texture2D.MipLevels = 1;
                    ID3D11ShaderResourceView* srv = nullptr;
                    if (SUCCEEDED(device->CreateShaderResourceView(tex, &srvd, &srv))) {
                        int ringSlot = int(capturedFrames % RING_SIZE);
                        int statSlot = int(capturedFrames % STAT_RING);

                        D3D11_MAPPED_SUBRESOURCE cbMap{};
                        if (SUCCEEDED(ctx->Map(cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &cbMap))) {
                            CsParams params;
                            params.w = W;
                            params.h = H;
                            params.mode = (td.Format == DXGI_FORMAT_R16G16B16A16_FLOAT) ? 1u : 0u;
                            params.sdrScale = disp.sdrWhiteScale;
                            std::memcpy(cbMap.pData, &params, sizeof(params));
                            ctx->Unmap(cb, 0);
                        }

                        ctx->CSSetShader(cs, nullptr, 0);
                        ctx->CSSetConstantBuffers(0, 1, &cb);
                        ctx->CSSetShaderResources(0, 1, &srv);
                        ID3D11UnorderedAccessView* uavs[2] = { ringUav[ringSlot], statUav };
                        ctx->CSSetUnorderedAccessViews(0, 2, uavs, nullptr);
                        ctx->Dispatch(GRID_W, GRID_H, 1);

                        ID3D11ShaderResourceView* nullSrv[1] = { nullptr };
                        ID3D11UnorderedAccessView* nullUav[2] = { nullptr, nullptr };
                        ctx->CSSetShaderResources(0, 1, nullSrv);
                        ctx->CSSetUnorderedAccessViews(0, 2, nullUav, nullptr);

                        ctx->CopyResource(statStaging[statSlot], statGpu);

                        QueryPerformanceCounter(&now);
                        double fms = (now.QuadPart - t0.QuadPart) * 1000.0 / freq.QuadPart;
                        pending.push_back(PendingReadback{capturedFrames, fms, fi.AccumulatedFrames, lastFormat, ringSlot, statSlot});
                        capturedFrames++;
                        if (fi.AccumulatedFrames == 1) accumEq1++;
                        totalAccum += fi.AccumulatedFrames;

                        // Drain frames with 2-frame latency to avoid GPU pipeline stalls
                        while (pending.size() >= 3) {
                            processReadback(pending.front());
                            pending.pop_front();
                        }
                        srv->Release();
                    }
                }
                tex->Release();
            }
        }
        if (res) res->Release();
        if (dup) dup->ReleaseFrame();
    }

    // Drain remaining frames
    while (!pending.empty()) {
        processReadback(pending.front());
        pending.pop_front();
    }

    QueryPerformanceCounter(&now);
    double totalMs = (now.QuadPart - t0.QuadPart) * 1000.0 / freq.QuadPart;

    std::fclose(framesFp);
    std::fclose(eventsFp);
    if (tilesFp) std::fclose(tilesFp);

    // Write summary.json
    FILE* sfp = nullptr;
    _wfopen_s(&sfp, (outDir / "summary.json").wstring().c_str(), L"w");
    if (sfp) {
        std::string gdiNarrow(disp.gdiName.begin(), disp.gdiName.end());
        std::string gdiEsc;
        for (char c : gdiNarrow) { if (c == '\\') gdiEsc += "\\\\"; else gdiEsc += c; }
        std::fprintf(sfp,
            "{\n"
            "  \"monitor_query\": \"%s\",\n"
            "  \"gdi_device\": \"%s\",\n"
            "  \"refresh_hz\": %.3f,\n"
            "  \"target_id\": %u,\n"
            "  \"sdr_white_scale\": %.3f,\n"
            "  \"width\": %u,\n"
            "  \"height\": %u,\n"
            "  \"dxgi_format\": %u,\n"
            "  \"duration_ms\": %.2f,\n"
            "  \"captured_frames\": %u,\n"
            "  \"accum_eq_1_frames\": %u,\n"
            "  \"accum_eq_1_pct\": %.2f,\n"
            "  \"total_accum_frames\": %u,\n"
            "  \"access_lost_count\": %u,\n"
            "  \"total_events\": %u,\n"
            "  \"whole_world_events\": %u,\n"
            "  \"sky_bg_events\": %u,\n"
            "  \"large_region_events\": %u,\n"
            "  \"object_disappear_events\": %u,\n"
            "  \"alternating_object_events\": %u,\n"
            "  \"dumps_saved\": %d\n"
            "}\n",
            monitorQuery.c_str(), gdiEsc.c_str(), disp.refreshHz, disp.targetId, disp.sdrWhiteScale,
            W, H, lastFormat, totalMs, capturedFrames, accumEq1,
            capturedFrames ? (100.0 * accumEq1 / capturedFrames) : 0.0,
            totalAccum, accessLostCount, eventCount,
            wholeCount, skyCount, regionCount, objCount, altCount, dumpsSaved);
        std::fclose(sfp);
    }

    if (dumpStaging) dumpStaging->Release();
    for (int i = 0; i < RING_SIZE; ++i) {
        if (ringUav[i]) ringUav[i]->Release();
        if (ringTex[i]) ringTex[i]->Release();
    }
    for (int i = 0; i < STAT_RING; ++i) if (statStaging[i]) statStaging[i]->Release();
    if (statUav) statUav->Release();
    if (statGpu) statGpu->Release();
    if (cb) cb->Release();
    if (dup) dup->Release();
    cs->Release();
    chosenOutput->Release();
    ctx->Release();
    device->Release();

    std::printf("Captured %u frames (%.1f%% accum==1) in %.1f s | events=%u (whole=%u sky=%u region=%u obj=%u alt=%u) | dumps=%d\n",
                capturedFrames, capturedFrames ? (100.0 * accumEq1 / capturedFrames) : 0.0,
                totalMs / 1000.0, eventCount, wholeCount, skyCount, regionCount, objCount, altCount, dumpsSaved);
    return 0;
}
