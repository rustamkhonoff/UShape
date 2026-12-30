#ifndef RUSTAMKHONOFF_U_SHAPE_STROKE_INCLUDED
#define RUSTAMKHONOFF_U_SHAPE_STROKE_INCLUDED

float travelOnRoundedPanel(float2 p, float2 h, float4 r, float4 straight, float4 starts)
{
    float2 topLeft = r.x - (h - p * float2(-1., 1.));
    float2 topRight = r.y - (h - p);
    float2 bottomRight = r.z - (h - p * float2(1., -1.));
    float2 bottomLeft = r.w - (h + p);

    if (r.y > 0. && min(topRight.x, topRight.y) > 0.)
        return straight.x + r.y * atan2(topRight.x, topRight.y);
    if (r.z > 0. && min(bottomRight.x, bottomRight.y) > 0.)
        return starts.y + straight.y + r.z * atan2(bottomRight.y, bottomRight.x);
    if (r.w > 0. && min(bottomLeft.x, bottomLeft.y) > 0.)
        return starts.z + straight.z + r.w * atan2(bottomLeft.x, bottomLeft.y);
    if (r.x > 0. && min(topLeft.x, topLeft.y) > 0.)
        return starts.w + straight.w + r.x * atan2(topLeft.y, topLeft.x);

    float2 edge = h - abs(p);
    if (edge.x < edge.y)
    {
        if (p.x >= 0.) return starts.y + clamp(h.y - r.y - p.y, 0., straight.y);
        return starts.w + clamp(p.y + h.y - r.w, 0., straight.w);
    }
    if (p.y >= 0.) return clamp(p.x + h.x - r.x, 0., straight.x);
    return starts.z + clamp(h.x - r.z - p.x, 0., straight.z);
}

float projectedFraction(float2 p, float2 from, float2 to)
{
    float2 segment = to - from;
    return saturate(dot(p - from, segment) / dot(segment, segment));
}

#ifdef USHAPE_CHAMFER
void considerChamferEdge(float2 p, float2 from, float2 to, float start, float edgeLength,
    inout float nearest, inout float travel)
{
    float2 segment = to - from;
    float2 relative = p - from;
    float t = saturate(dot(relative, segment) / max(dot(segment, segment), .000001));
    float2 delta = relative - segment * t;
    float distanceSquared = dot(delta, delta);
    if (distanceSquared >= nearest) return;
    nearest = distanceSquared;
    travel = start + t * edgeLength;
}

float travelOnChamferedPanel(float2 p, float2 h, float4 r, float4 straight, float4 starts, float4 cuts)
{
    float2 topLeft = float2(-h.x + r.x, h.y);
    float2 topRight = float2(h.x - r.y, h.y);
    float2 rightTop = float2(h.x, h.y - r.y);
    float2 rightBottom = float2(h.x, -h.y + r.z);
    float2 bottomRight = float2(h.x - r.z, -h.y);
    float2 bottomLeft = float2(-h.x + r.w, -h.y);
    float2 leftBottom = float2(-h.x, -h.y + r.w);
    float2 leftTop = float2(-h.x, h.y - r.x);
    float nearest = 1e30;
    float travel = 0.;
    considerChamferEdge(p, topLeft, topRight, starts.x, straight.x, nearest, travel);
    considerChamferEdge(p, topRight, rightTop, starts.x + straight.x, cuts.x, nearest, travel);
    considerChamferEdge(p, rightTop, rightBottom, starts.y, straight.y, nearest, travel);
    considerChamferEdge(p, rightBottom, bottomRight, starts.y + straight.y, cuts.y, nearest, travel);
    considerChamferEdge(p, bottomRight, bottomLeft, starts.z, straight.z, nearest, travel);
    considerChamferEdge(p, bottomLeft, leftBottom, starts.z + straight.z, cuts.z, nearest, travel);
    considerChamferEdge(p, leftBottom, leftTop, starts.w, straight.w, nearest, travel);
    considerChamferEdge(p, leftTop, topLeft, starts.w + straight.w, cuts.w, nearest, travel);
    return travel;
}
#endif

float2 strokeTravel(Varyings i, bool uniformRadius)
{
    float2 h = i.instance.yz;
    float4 r = i.radii;
    float4 straight = max(0., h.xyxy * 2. - r - r.yzwx);
    #ifdef USHAPE_CHAMFER
    float4 cuts = r.yzwx * 1.4142135623730951;
    float4 sections = straight + cuts;
    #else
    float4 sections = straight + r.yzwx * 1.5707963267948966;
    #endif
    float4 starts = float4(0., sections.x, sections.x + sections.y, sections.x + sections.y + sections.z);
    float total = starts.w + sections.w;
    #ifdef USHAPE_CHAMFER
    float travel = travelOnChamferedPanel(i.panelAndFillPoint.xy, h, r, straight, starts, cuts);
    #else
    float travel = travelOnRoundedPanel(i.panelAndFillPoint.xy, h, r, straight, starts);
    #endif

    uint side = (uint)i.pointer.x;
    UNITY_BRANCH
    if (side != 0u)
    {
        float2 sideSize = sizeOnPointerSide(h, side);
        float halfWidth = i.pointer.z;
        float height = i.pointer.w;
        float direction = side == 2u || side == 3u ? -1. : 1.;
        float2 local = pointOnPointerSide(i.panelAndFillPoint.xy, side) - float2(i.pointer.y, sideSize.y);
        local.x *= direction;
        float baseStart = starts[side - 1u] + sideSize.x - r[side - 1u] + i.pointer.y * direction - halfWidth;
        float slopeLength = length(float2(halfWidth, height));
        float extra = 2. * (slopeLength - halfWidth);
        total += extra;

        if (local.y >= 0. || abs(local.x) < halfWidth)
        {
            float2 left = float2(-halfWidth, 0.);
            float2 tip = float2(0., height);
            float2 right = float2(halfWidth, 0.);
            float first = projectedFraction(local, left, tip);
            float second = projectedFraction(local, tip, right);
            float2 a = local - lerp(left, tip, first);
            float2 b = local - lerp(tip, right, second);
            float firstSquared = dot(a, a);
            float secondSquared = dot(b, b);
            float panel = panelDistance(i.panelAndFillPoint.xy, h, r, uniformRadius);
            bool baseIsHidden = abs(local.x) < halfWidth && abs(panel) >= abs(local.y);
            if (baseIsHidden || min(firstSquared, secondSquared) <= panel * panel)
            {
                float along = firstSquared <= secondSquared ? first : 1. + second;
                return float2(baseStart + along * slopeLength, total);
            }
        }

        if (travel > baseStart + halfWidth * 2.)
            travel += extra;
    }

    return float2(travel, total);
}

float strokePatternMask(uint pattern, float4 config, float2 travel, float width,
    float distanceFromMidline, float aa)
{
    if (pattern == 0u || (pattern == 1u && config.y <= .001)) return 1.;

    float mark = pattern == 2u ? width : config.x;
    float requested = mark + config.y;
    // Fit whole repetitions to the perimeter to avoid a broken mark at the wrap.
    float repeats = max(1., floor(travel.y / max(.1, requested) + .5));
    float step = travel.y / repeats;
    float fromCenter = abs(frac(travel.x / max(.001, step) - config.z + .5) - .5) * step;
    if (pattern == 2u)
        return coverage(length(float2(fromCenter, distanceFromMidline)) - min(width, step) * .5, aa * .65);

    float halfMark = .5 * step * mark / max(.1, requested);
    return coverage(fromCenter - halfMark, aa * .65);
}

#endif
