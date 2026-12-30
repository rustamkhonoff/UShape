Shader "RustamKhonoff/UShape"
{
    Properties
    {
        [PerRendererData] _MainTex ("Texture", 2D) = "white" {}
        [HideInInspector] _GradientTex ("Gradients", 2D) = "white" {}
        _StyleTex ("Styles", 2D) = "white" {}
        [HideInInspector] _SpriteField ("Sprite Distance Field", 2D) = "white" {}
        [HideInInspector] _SpriteArt ("Sprite Artwork", 2D) = "white" {}
        [HideInInspector] _SpriteMetrics ("Sprite Metrics", Vector) = (1,1,1,1)
        [HideInInspector] _SpriteDecode ("Sprite Distance Decode", Vector) = (1,0,0,0)
        _Color ("Tint", Color) = (1,1,1,1)
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Stencil
        {
            Ref [_Stencil]
            CompFront [_StencilComp]
            CompBack [_StencilComp]
            PassFront Keep
            PassBack [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }
        Cull Off Lighting Off ZWrite Off ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]
        Pass
        {
            Name "Default"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP
            #pragma multi_compile_local _ USHAPE_SPRITE
            #pragma multi_compile_local_fragment _ USHAPE_GRADIENT_CENTER
            #pragma multi_compile_local_fragment _ USHAPE_CHAMFER
            #include "UnityCG.cginc"

            struct Attributes
            {
                float4 vertex : POSITION;
                half4 color : COLOR;
                float2 positionInPanel : TEXCOORD0;
                float4 instance : TEXCOORD1; // Slot, half width, half height, writes stencil.
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                half4 color : COLOR;
                float4 panelAndFillPoint : TEXCOORD0;
                nointerpolation float4 instance : TEXCOORD1;
                #ifdef USHAPE_SPRITE
                nointerpolation float3 spriteMapping : TEXCOORD2; // Inverse size and local distance range.
                #else
                nointerpolation float4 radii : TEXCOORD2;
                nointerpolation float4 borderInsets : TEXCOORD13; // Left, bottom, right, top.
                #endif
                nointerpolation float4 effects : TEXCOORD3;
                nointerpolation float4 fill : TEXCOORD4;
                nointerpolation float4 fillSpec : TEXCOORD5; // Gradient type, fill cutoff (yz), gradient offset.
                nointerpolation float4 pointer : TEXCOORD7;
                nointerpolation float4 innerReach : TEXCOORD8;
                nointerpolation float4 borderStroke : TEXCOORD9;
                nointerpolation float4 outlineStroke : TEXCOORD10;
                float3 blink : TEXCOORD11; // Signed distance to band center, core half width, falloff.
                nointerpolation half4 blinkColor : TEXCOORD12;
                #ifdef UNITY_UI_CLIP_RECT
                float4 mask : TEXCOORD6;
                #endif
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The style texture stores packed integer flags that must survive sampling exactly.
            sampler2D_float _StyleTex;
            sampler2D _GradientTex;
            #ifdef USHAPE_SPRITE
            sampler2D_float _SpriteField;
            sampler2D _SpriteArt;
            float4 _SpriteMetrics, _SpriteDecode;
            #endif
            half4 _Color;
            float _UShapeBlinkTime;
            int _UIVertexColorAlwaysGammaSpace;
            float _ColorMask, _StencilOp;
            float4 _ClipRect;
            float _UIMaskSoftnessX, _UIMaskSoftnessY;

            // Matches StyleWidth and Capacity in PanelAtlas. Unfiltered reads are safe at texel centers.
            float4 style(float slot, float entry)
            {
                return tex2Dlod(_StyleTex, float4((entry + .5) / 36., (slot + .5) / 64., 0, 0));
            }

            float2 gradientPoint(float2 position, float2 size, float4 transform, float2 direction)
            {
                float2 q = (position / size + .5 - transform.xy) / transform.zw;
                return float2(dot(q, direction), dot(q, float2(-direction.y, direction.x)));
            }

            // Express each side in coordinates where the pointer extends along positive Y.
            float2 pointOnPointerSide(float2 p, uint side)
            {
                if (side == 2u) return p.yx;
                if (side == 3u) return float2(p.x, -p.y);
                if (side == 4u) return float2(p.y, -p.x);
                return p;
            }

            float4 radiiOnPointerSide(float4 r, uint side)
            {
                if (side == 2u) return r.zyxw;
                if (side == 3u) return r.wzyx;
                if (side == 4u) return r.wxyz;
                return r;
            }

            float2 sizeOnPointerSide(float2 halfSize, uint side)
            {
                return side == 2u || side == 4u ? halfSize.yx : halfSize;
            }

            float4 fitPointer(float4 data, float2 halfSize, float4 radii)
            {
                uint side = (uint)data.x;
                float halfEdge = sizeOnPointerSide(halfSize, side).x;
                float2 edgeRadii = radiiOnPointerSide(radii, side).xy;
                float left = -halfEdge + edgeRadii.x;
                float right = halfEdge - edgeRadii.y;
                float halfWidth = .5 * min(data.z, right - left);
                if (halfWidth <= .0001) return 0.;
                float center = clamp(lerp(-halfEdge, halfEdge, data.y), left + halfWidth, right - halfWidth);
                return float4(data.x, center, halfWidth, data.w);
            }

            float4 animatedStroke(float slot, float entry, uint mode)
            {
                UNITY_BRANCH
                if (mode == 0u) return float4(0., 0., 0., 1.);

                float4 config = style(slot, entry);
                uint motion = mode >> 2u;
                float alpha = 1.;
                if (motion == 1u)
                    config.z = frac(config.z + _Time.y * config.w);
                else if (motion == 2u && config.w != 0.)
                    alpha = .675 + .325 * cos(frac(config.z + _Time.y * config.w) * 6.28318530718);
                return float4(config.xyz, alpha);
            }

            void animatedBlink(float slot, float2 halfSize, float2 p, float4 pointer,
                out float3 blink, out half4 blinkColor)
            {
                blink = 0;
                blinkColor = 0;
                float3 timing = style(slot, 33.).xyz;
                float elapsed = _UShapeBlinkTime - timing.x;
                if (elapsed < 0.) return;
                float phase = fmod(elapsed, timing.y + timing.z);
                if (phase >= timing.y) return;

                float4 band = style(slot, 31.);
                float extent = dot(halfSize, abs(band.xy));
                float low = -extent;
                float high = extent;
                uint side = (uint)pointer.x;
                if (side != 0u)
                {
                    float2 tip = float2(pointer.y, sizeOnPointerSide(halfSize, side).y + pointer.w);
                    // Project the tip and travel direction in the same side coordinates.
                    float projectedTip = dot(tip, pointOnPointerSide(band.xy, side));
                    low = min(low, projectedTip);
                    high = max(high, projectedTip);
                }

                float tail = band.z + band.w;
                float center = lerp(low - tail, high + tail, phase / timing.y);
                blink = float3(dot(p, band.xy) - center, band.zw);
                blinkColor = style(slot, 32.);
            }

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.panelAndFillPoint = float4(v.positionInPanel, 0., 0.);
                o.instance = v.instance;
                #ifndef UNITY_COLORSPACE_GAMMA
                if (_UIVertexColorAlwaysGammaSpace)
                    v.color.rgb = GammaToLinearSpace(v.color.rgb);
                #endif
                o.color = v.color * _Color;

                float slot = v.instance.x;
                float2 size = v.instance.yz * 2.;
                #ifndef USHAPE_SPRITE
                float4 radii = style(slot, 0.);
                float2 horizontal = max(float2(radii.x + radii.y, radii.w + radii.z), .001);
                float2 vertical = max(float2(radii.x + radii.w, radii.y + radii.z), .001);
                float factor = min(1., min(size.x / max(horizontal.x, horizontal.y), size.y / max(vertical.x, vertical.y)));
                o.radii = radii * factor;
                #endif
                o.effects = style(slot, 1.);
                o.fill = style(slot, 2.);
                uint flags = (uint)o.effects.z;
                #ifdef USHAPE_SPRITE
                float2 distanceRange = size * _SpriteMetrics.zw;
                o.spriteMapping = float3(1. / size, min(distanceRange.x, distanceRange.y));
                o.effects.xy = min(o.effects.xy, .95 * o.spriteMapping.z);
                // Only pulse changes the alpha of a solid sprite stroke.
                o.borderStroke = animatedStroke(slot, 29., o.effects.x > 0. && (flags & (12u << 5u)) == (8u << 5u) ? 8u : 0u);
                o.outlineStroke = animatedStroke(slot, 30., o.effects.y > 0. && (flags & (12u << 9u)) == (8u << 9u) ? 8u : 0u);
                #else
                o.borderInsets = 0.;
                UNITY_BRANCH
                if (o.effects.x > 0.)
                {
                    o.borderInsets = style(slot, 35.) * o.effects.x;
                    if (all(o.borderInsets == o.borderInsets.x))
                        o.effects.x = o.borderInsets.x;
                    else
                        flags |= 1u << 17u;
                    o.effects.z = (float)flags;
                }
                o.borderStroke = animatedStroke(slot, 29., o.effects.x > 0. ? (flags >> 5u) & 15u : 0u);
                o.outlineStroke = animatedStroke(slot, 30., o.effects.y > 0. ? (flags >> 9u) & 15u : 0u);
                #endif
                o.fillSpec = 0;
                UNITY_BRANCH
                if ((flags & 4u) != 0u)
                {
                    float4 spec = style(slot, 3.);
                    o.fillSpec.xw = spec.xw;
                    o.panelAndFillPoint.zw = gradientPoint(v.positionInPanel, size, style(slot, 4.), spec.yz);
                }

                o.pointer = 0;
                #ifndef USHAPE_SPRITE
                UNITY_BRANCH
                if ((flags & 16u) != 0u)
                    o.pointer = fitPointer(style(slot, 27.), v.instance.yz, o.radii);
                #endif

                o.blink = 0;
                o.blinkColor = 0;
                UNITY_BRANCH
                if ((flags & 8192u) != 0u)
                    animatedBlink(slot, v.instance.yz, v.positionInPanel, o.pointer, o.blink, o.blinkColor);

                o.innerReach = 0;
                UNITY_BRANCH
                if ((uint)o.effects.w >= 8u)
                {
                    o.innerReach = style(slot, 28.);
                    #ifdef USHAPE_SPRITE
                    o.innerReach.x = 1.42 * length(max(o.innerReach.xy, o.innerReach.zw));
                    #endif
                }

                uint fillMode = (flags >> 14u) & 3u;
                UNITY_BRANCH
                if (fillMode != 0u)
                {
                    float amount = style(slot, 34.).r;
                    if (amount >= 1.)
                        o.effects.z = (float)(flags & ~(3u << 14u));
                    else if (amount > 0.)
                    {
                        if (fillMode == 3u)
                        {
                            float s, c;
                            sincos(amount * 6.28318530718, s, c);
                            o.fillSpec.yz = float2(s, c);
                        }
                        else
                        {
                            bool horizontal = fillMode == 1u;
                            float extent = horizontal ? v.instance.y : v.instance.z;
                            uint side = (uint)o.pointer.x;
                            float start = -extent - (side == (horizontal ? 4u : 3u) ? o.pointer.w : 0.);
                            float end = extent + (side == (horizontal ? 2u : 1u) ? o.pointer.w : 0.);
                            o.fillSpec.yz = float2(lerp(start, end, amount), 1.);
                        }
                    }
                }

                // Tell the fragment shader when a pixel away from every edge needs more than its fill.
                if (o.blinkColor.a > 0. || o.effects.w >= 8. || v.instance.w > .5
                    || (((uint)o.effects.z >> 14u) & 3u) != 0u)
                    o.effects.z += 262144.;

                #ifdef UNITY_UI_CLIP_RECT
                float4 bounds = clamp(_ClipRect, -2e10, 2e10);
                float2 pixelSize = o.vertex.w / abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));
                o.mask = float4(v.vertex.xy * 2. - bounds.xy - bounds.zw,
                    .25 / (.25 * float2(_UIMaskSoftnessX, _UIMaskSoftnessY) + abs(pixelSize)));
                #endif
                return o;
            }

            #ifdef USHAPE_CHAMFER
            float4 chamferPlanes(float2 p, float2 halfSize, float4 sizes)
            {
                float4 diagonals = float4(-p.x + p.y, p.x + p.y, p.x - p.y, -p.x - p.y);
                return (diagonals + sizes - halfSize.x - halfSize.y) * .7071067811865475;
            }

            float maxCorner(float4 values)
            {
                return max(max(values.x, values.y), max(values.z, values.w));
            }
            #endif

            float panelDistance(float2 p, float2 halfSize, float4 radii, bool uniformRadius)
            {
                float2 edge = halfSize - abs(p);
                #ifdef USHAPE_CHAMFER
                return max(-min(edge.x, edge.y), maxCorner(chamferPlanes(p, halfSize, radii)));
                #else
                UNITY_BRANCH
                if (uniformRadius)
                {
                    float2 q = radii.x - edge;
                    return length(max(q, 0.)) + min(max(q.x, q.y), 0.) - radii.x;
                }
                // Use each arc center, since an unequal radius can extend past the panel midpoint.
                float2 topLeft = halfSize - p * float2(-1., 1.);
                float2 topRight = halfSize - p;
                float2 bottomRight = halfSize - p * float2(1., -1.);
                float2 bottomLeft = halfSize + p;
                if (max(topLeft.x, topLeft.y) < radii.x)
                    return length(radii.x - topLeft) - radii.x;
                if (max(topRight.x, topRight.y) < radii.y)
                    return length(radii.y - topRight) - radii.y;
                if (max(bottomRight.x, bottomRight.y) < radii.z)
                    return length(radii.z - bottomRight) - radii.z;
                if (max(bottomLeft.x, bottomLeft.y) < radii.w)
                    return length(radii.w - bottomLeft) - radii.w;
                return -min(edge.x, edge.y);
                #endif
            }

            float segmentDistanceSquared(float2 p, float2 a, float2 b)
            {
                float2 delta = b - a;
                float2 relative = p - a;
                float2 nearest = relative - delta * saturate(dot(relative, delta) / max(dot(delta, delta), .000001));
                return dot(nearest, nearest);
            }

            float cornerDistanceSquared(float2 p, float2 center, float radius, float2 direction)
            {
                #ifdef USHAPE_CHAMFER
                return segmentDistanceSquared(p, center + float2(direction.x * radius, 0.),
                    center + float2(0., direction.y * radius));
                #else
                float2 q = (p - center) * direction;
                if (min(q.x, q.y) >= 0.)
                {
                    float d = length(q) - radius;
                    return d * d;
                }

                float2 endpoint = q.x > q.y ? float2(radius, 0.) : float2(0., radius);
                float2 delta = q - endpoint;
                return dot(delta, delta);
                #endif
            }

            float otherPanelEdgesSquared(float2 p, float2 halfSize, float4 radii, float nearest)
            {
                float x = halfSize.x;
                float y = halfSize.y;
                nearest = min(nearest, segmentDistanceSquared(p, float2(-x, -y + radii.w), float2(-x, y - radii.x)));
                nearest = min(nearest, segmentDistanceSquared(p, float2(x, -y + radii.z), float2(x, y - radii.y)));
                nearest = min(nearest, segmentDistanceSquared(p, float2(-x + radii.w, -y), float2(x - radii.z, -y)));
                nearest = min(nearest, cornerDistanceSquared(p, float2(-x + radii.x, y - radii.x), radii.x, float2(-1., 1.)));
                nearest = min(nearest, cornerDistanceSquared(p, float2(x - radii.y, y - radii.y), radii.y, float2(1., 1.)));
                nearest = min(nearest, cornerDistanceSquared(p, float2(x - radii.z, -y + radii.z), radii.z, float2(1., -1.)));
                return min(nearest, cornerDistanceSquared(p, float2(-x + radii.w, -y + radii.w), radii.w, float2(-1., -1.)));
            }

            float shapeDistance(Varyings i, float2 p, bool uniformRadius)
            {
                #ifdef USHAPE_SPRITE
                float2 uv = p * i.spriteMapping.xy * _SpriteMetrics.xy + .5;
                return (tex2Dlod(_SpriteField, float4(uv, 0., 0.)).r * _SpriteDecode.x + _SpriteDecode.y) * i.spriteMapping.z;
                #else
                float panel = panelDistance(p, i.instance.yz, i.radii, uniformRadius);
                uint side = (uint)i.pointer.x;
                UNITY_BRANCH
                if (side == 0u) return panel;

                float2 halfSize = sizeOnPointerSide(i.instance.yz, side);
                float2 oriented = pointOnPointerSide(p, side);
                float2 local = oriented - float2(i.pointer.y, halfSize.y);
                float halfWidth = i.pointer.z;
                float height = i.pointer.w;
                bool overBase = abs(local.x) < halfWidth;

                // Below the pointer, an edge closer than its base cannot be replaced by either slope.
                if (local.y < 0. && (!overBase || abs(panel) < -local.y)) return panel;

                float2 tip = float2(0., height);
                float nearest = min(segmentDistanceSquared(local, float2(-halfWidth, 0.), tip),
                    segmentDistanceSquared(local, float2(halfWidth, 0.), tip));
                bool insidePointer = local.y >= 0. && local.y <= height * (1. - abs(local.x) / halfWidth);
                if (!overBase)
                {
                    nearest = min(nearest, panel * panel);
                }
                else if (local.y < 0.)
                {
                    // The flat base is internal. Only the other edges and corner arcs survive.
                    nearest = otherPanelEdgesSquared(oriented, halfSize, radiiOnPointerSide(i.radii, side), nearest);
                }
                return (insidePointer || panel < 0. ? -1. : 1.) * sqrt(nearest);
                #endif
            }

            float coverage(float distance, float aa)
            {
                return 1. - smoothstep(-aa, aa, distance);
            }

            #ifndef USHAPE_SPRITE
            float insetCornerDistance(float2 q, float radius, float2 inset, float straightDistance)
            {
                float2 axes = radius - inset;
                if (any(axes <= .0001)) return straightDistance;
                if (axes.x == axes.y) return max(straightDistance, length(q) - axes.x);

                // The inner quarter ellipse keeps the outer arc's center. With a
                // zero inset on one axis, the two edges meet at the unpainted side.
                float2 unit = q / axes;
                float sdf = (dot(unit, unit) - 1.) / max(.0001, 2. * length(unit / axes));
                return max(straightDistance, sdf);
            }

            float partialBorderInset(Varyings i, float2 p)
            {
                float4 inset = i.borderInsets;
                float2 lower = i.instance.yz + p;
                float2 upper = i.instance.yz - p;
                float2 edges = min(lower - inset.xy, upper - inset.zw);
                float straight = -min(edges.x, edges.y);
                float4 r = i.radii;
                #ifdef USHAPE_CHAMFER
                // Interpolate the inset between the two sides meeting at each cut.
                float4 along = saturate(.5 + .5 * float4(lower.x - upper.y, upper.x - upper.y,
                    upper.x - lower.y, lower.x - lower.y) / max(r, .0001));
                float4 cutInset = lerp(inset.xzzx, inset.wwyy, along) * step(.00001, r);
                return max(straight, maxCorner(chamferPlanes(p, i.instance.yz, r) + cutInset));
                #else
                if (max(lower.x, upper.y) < r.x)
                    return insetCornerDistance(r.x - float2(lower.x, upper.y), r.x, inset.xw, straight);
                if (max(upper.x, upper.y) < r.y)
                    return insetCornerDistance(r.y - upper, r.y, inset.zw, straight);
                if (max(upper.x, lower.y) < r.z)
                    return insetCornerDistance(r.z - float2(upper.x, lower.y), r.z, inset.zy, straight);
                if (max(lower.x, lower.y) < r.w)
                    return insetCornerDistance(r.w - lower, r.w, inset.xy, straight);
                return straight;
                #endif
            }
            #endif

            float fillCoverage(Varyings i, uint mode, float aa)
            {
                float2 parameters = i.fillSpec.yz;
                if (all(parameters == 0.)) return 0.;
                float2 p = i.panelAndFillPoint.xy;
                if (mode != 3u)
                    return coverage((mode == 1u ? p.x : p.y) - parameters.x, aa);

                // A clockwise sector is the intersection of the two half-planes up
                // to half a turn, and their union for larger sweeps.
                float start = -p.x;
                float end = dot(p, float2(parameters.y, -parameters.x));
                return coverage(parameters.x >= 0. ? max(start, end) : min(start, end), aa);
            }

            #ifndef USHAPE_SPRITE
            #include "ShapeStroke.cginc"
            #endif

            half4 sampleRamp(float slot, float lane, half4 tint, float2 q, float2 spec)
            {
                uint rampFlags = (uint)spec.x;
                uint type = rampFlags & 7u;
                float t;
                // Only angular gradients pay for atan2. The type is constant across a panel.
                UNITY_BRANCH
                if (type == 3u)
                    t = frac(atan2(q.y, q.x) / 6.28318530718 + 1. + spec.y);
                else
                {
                    t = q.x + .5;
                    UNITY_BRANCH
                    if (type == 2u) t = length(q) * 2.;
                    else if (type == 4u) t = (abs(q.x) + abs(q.y)) * 2.;
                    t = saturate(t + spec.y);
                }
                float x = t * 255.;
                if ((rampFlags & 8u) != 0u) x = floor(x + .5);
                return tex2Dlod(_GradientTex, float4((x + .5) / 256., (slot * 3. + lane + .5) / 192., 0, 0)) * tint;
            }

            half4 sampleStrokePaint(Varyings i, float slot, float lane, half4 tint, float4 spec)
            {
                if (spec.x < .5) return tint;
                float2 q = gradientPoint(i.panelAndFillPoint.xy, i.instance.yz * 2., style(slot, 4. + lane * 3.), spec.yz);
                return sampleRamp(slot, lane, tint, q, spec.xw);
            }

            half4 premultiply(half4 color, float mask)
            {
                half alpha = saturate(color.a) * mask;
                return half4(color.rgb * alpha, alpha);
            }

            half4 over(half4 under, half4 top) { return top + under * (1. - top.a); }

            half4 finishSurface(half4 surface, half4 tint, float clipAlpha)
            {
                surface.rgb *= tint.rgb * tint.a;
                surface.a *= tint.a;
                #ifdef UNITY_UI_CLIP_RECT
                surface *= clipAlpha;
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(surface.a - .001);
                #endif
                return surface;
            }

            bool innerShadowsMayContribute(Varyings i, float aa, float bodyDistance)
            {
                #ifdef USHAPE_SPRITE
                return bodyDistance + i.innerReach.x + aa + .02 * i.spriteMapping.z >= 0.;
                #else
                float2 position = i.panelAndFillPoint.xy;
                float2 halfSize = i.instance.yz;
                float2 margin = min(halfSize + position - i.innerReach.xy, halfSize - position - i.innerReach.zw);
                float radius = max(max(i.radii.x, i.radii.y), max(i.radii.z, i.radii.w));
                // Offsets and blur determine the straight edge bands. A rounded
                // corner can only contribute where both axes are close to its edges.
                return min(margin.x, margin.y) < aa || max(margin.x, margin.y) < radius + aa;
                #endif
            }

            half4 composeShadows(Varyings i, float aa, bool uniformRadius, int count, bool outer, float bodyDistance)
            {
                // Atlas layout matches OuterShadowStart and InnerShadowStart in PanelAtlas.
                float start = outer ? 11. : 19.;
                half4 stack = 0;
                for (int layer = count - 1; layer >= 0; --layer)
                {
                    float entry = start + layer * 2.;
                    float4 shadow = style(i.instance.x, entry + 1.);
                    #ifdef USHAPE_SPRITE
                    float limit = .95 * i.spriteMapping.z;
                    shadow.w = clamp(shadow.w, -limit, limit);
                    shadow.z = min(shadow.z, limit - abs(shadow.w));
                    #endif
                    float distance = bodyDistance;
                    UNITY_BRANCH
                    if (any(shadow.xy != 0.))
                        distance = shapeDistance(i, i.panelAndFillPoint.xy - shadow.xy, uniformRadius);
                    float mask = outer
                        ? coverage(distance - shadow.w, max(aa, shadow.z))
                        : 1. - coverage(distance + shadow.w, max(aa, shadow.z));
                    UNITY_BRANCH
                    if (mask > 0.)
                        stack = over(stack, premultiply(style(i.instance.x, entry), mask));
                }
                return stack;
            }

            half4 frag(Varyings i, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                uint flags = (uint)i.effects.z;
                bool uniformRadius = (flags & 8u) != 0u;
                float2 position = i.panelAndFillPoint.xy;
                // Local pixel size stays stable across UV discontinuities at adjacent panels.
                float2 dx = ddx(position);
                float2 dy = ddy(position);
                float pixelSizeSquared = max(1e-8, max(dot(dx, dx), dot(dy, dy)));
                float clipAlpha = 1.;
                #ifdef UNITY_UI_CLIP_RECT
                float2 clipFactor = saturate((_ClipRect.zw - _ClipRect.xy - abs(i.mask.xy)) * i.mask.zw);
                UNITY_BRANCH
                if (any(clipFactor <= 0.))
                {
                    #ifdef UNITY_UI_ALPHACLIP
                    clip(-1.);
                    #else
                    if (i.instance.w > .5 && !frontFace) clip(-1.);
                    #endif
                    return 0.;
                }
                clipAlpha = clipFactor.x * clipFactor.y;
                #endif

                #ifndef USHAPE_SPRITE
                // Pixels away from every edge only need the fill. The gradient variant keeps
                // its texture read out of the solid one.
                #ifdef USHAPE_GRADIENT_CENTER
                const uint centerFill = 4u;
                #else
                const uint centerFill = 0u;
                #endif
                UNITY_BRANCH
                if ((flags & 4u) == centerFill)
                {
                    // The largest corner bounds the distance to the edge for any mix of corners.
                    float cornerSize = max(max(i.radii.x, i.radii.y), max(i.radii.z, i.radii.w));
                    float2 margin = i.instance.yz - abs(position);
                    float nearestEdge = min(margin.x, margin.y);
                    #ifdef USHAPE_CHAMFER
                    nearestEdge = min(nearestEdge, (margin.x + margin.y - cornerSize) * .7071067811865475);
                    #else
                    UNITY_BRANCH
                    if (max(margin.x, margin.y) < cornerSize)
                        nearestEdge = cornerSize - length(cornerSize - margin);
                    #endif
                    float insetMargin = nearestEdge - i.effects.x;
                    // Beyond the antialiasing band, fill coverage is one and edge effects are zero.
                    UNITY_BRANCH
                    if (insetMargin > 0. && insetMargin * insetMargin > pixelSizeSquared)
                    {
                        bool onlyFill = true;
                        float amount = 1.;
                        UNITY_BRANCH
                        if ((flags & 262144u) != 0u)
                        {
                            // Inner shadows and Blink usually leave a part of the center untouched.
                            float centerAa = sqrt(pixelSizeSquared);
                            onlyFill = (i.instance.w < .5 || frontFace)
                                && (i.blinkColor.a <= 0. || abs(i.blink.x) >= i.blink.y + i.blink.z)
                                && (i.effects.w < 8. || !innerShadowsMayContribute(i, centerAa, 0.));
                            uint centerFillMode = (flags >> 14u) & 3u;
                            if (centerFillMode != 0u) amount = fillCoverage(i, centerFillMode, centerAa);
                        }
                        UNITY_BRANCH
                        if (onlyFill)
                        {
                            if (i.instance.w > .5) clip(_ColorMask - .5);
                            UNITY_BRANCH
                            if (amount <= 0.) return finishSurface(0., i.color, clipAlpha);
                            half4 paint = i.fill;
                            #ifdef USHAPE_GRADIENT_CENTER
                            paint = sampleRamp(i.instance.x, 0., paint, i.panelAndFillPoint.zw, i.fillSpec.xw);
                            #endif
                            return finishSurface(premultiply(paint, 1.) * amount, i.color, clipAlpha);
                        }
                    }
                }
                #endif

                float aa = sqrt(pixelSizeSquared);
                float slot = i.instance.x;
                uint shadowCounts = (uint)i.effects.w;
                int outerCount = (int)(shadowCounts & 7u);
                int innerCount = (int)(shadowCounts >> 3u);
                float distance = shapeDistance(i, position, uniformRadius);
                UNITY_BRANCH
                if (i.instance.w > .5)
                {
                    if (!frontFace)
                    {
                        #ifdef UNITY_UI_ALPHACLIP
                        // The silhouette also clears the same bits on the uGUI pop draw.
                        clip(_StencilOp - .5);
                        clip(-distance);
                        #ifdef UNITY_UI_CLIP_RECT
                        clip(clipFactor.x * clipFactor.y - .001);
                        #endif
                        return 0.;
                        #else
                        clip(-1.);
                        #endif
                    }
                    clip(_ColorMask - .5);
                }
                float body = coverage(distance, aa);
                float interior = body;
                if (i.effects.x > 0.)
                {
                    #ifndef USHAPE_SPRITE
                    UNITY_BRANCH
                    if ((flags & (1u << 17u)) == 0u)
                        interior = coverage(distance + i.effects.x, aa);
                    else if (body > 0.)
                    {
                        float insetDistance = partialBorderInset(i, position);
                        UNITY_BRANCH
                        if (i.pointer.x > 0.)
                            insetDistance = distance + max(0., insetDistance -
                                panelDistance(position, i.instance.yz, i.radii, uniformRadius));
                        interior = min(body, coverage(insetDistance, aa));
                    }
                    #else
                    interior = coverage(distance + i.effects.x, aa);
                    #endif
                }
                float border = body - interior;
                float outline = i.effects.y > 0. && body < 1. ? coverage(distance - i.effects.y, aa) - body : 0.;

                #ifndef USHAPE_SPRITE
                uint borderMode = (flags >> 5u) & 15u;
                uint outlineMode = (flags >> 9u) & 15u;
                uint borderPattern = borderMode & 3u;
                uint outlinePattern = outlineMode & 3u;
                float2 travel = 0.;
                UNITY_BRANCH
                if ((border > 0. && borderPattern != 0u) || (outline > 0. && outlinePattern != 0u))
                    travel = strokeTravel(i, uniformRadius);

                UNITY_BRANCH
                if (border > 0. && borderPattern != 0u)
                {
                    border *= strokePatternMask(borderPattern, i.borderStroke, travel,
                        i.effects.x, distance + i.effects.x * .5, aa);
                    interior = body - border;
                }
                #endif

                half4 surface = 0;
                UNITY_BRANCH
                if (interior > 0.)
                {
                    uint fillMode = (flags >> 14u) & 3u;
                    float amountCoverage = 1.;
                    UNITY_BRANCH
                    if (fillMode != 0u)
                        amountCoverage = fillCoverage(i, fillMode, aa);
                    UNITY_BRANCH
                    if (amountCoverage > 0.)
                    {
                        half4 paint = i.fill;
                        UNITY_BRANCH
                        if ((flags & 4u) != 0u)
                            paint = sampleRamp(slot, 0., paint, i.panelAndFillPoint.zw, i.fillSpec.xw);
                        #ifdef USHAPE_SPRITE
                        UNITY_BRANCH
                        if ((flags & 65536u) != 0u)
                            paint *= tex2Dgrad(_SpriteArt, position * i.spriteMapping.xy + .5, dx * i.spriteMapping.xy, dy * i.spriteMapping.xy);
                        #endif
                        half4 fill = premultiply(paint, 1.);
                        UNITY_BRANCH
                        if (innerCount > 0 && innerShadowsMayContribute(i, aa, distance))
                            fill = over(fill, composeShadows(i, aa, uniformRadius, innerCount, false, distance));
                        surface += fill * (interior * amountCoverage);
                    }
                }

                UNITY_BRANCH
                if (border > 0.)
                    surface += premultiply(sampleStrokePaint(i, slot, 1., style(slot, 5.), style(slot, 6.)), border * i.borderStroke.w);

                UNITY_BRANCH
                if (i.blinkColor.a > 0. && surface.a > 0.)
                {
                    float inner = max(0., i.blink.y - aa);
                    float outer = i.blink.y + i.blink.z;
                    float mask = 1. - smoothstep(inner, outer, abs(i.blink.x));
                    surface.rgb = lerp(surface.rgb, i.blinkColor.rgb * surface.a, saturate(i.blinkColor.a) * mask);
                }

                UNITY_BRANCH
                if (outline > 0.)
                {
                    #ifndef USHAPE_SPRITE
                    UNITY_BRANCH
                    if (outlinePattern != 0u)
                        outline *= strokePatternMask(outlinePattern, i.outlineStroke, travel,
                            i.effects.y, distance - i.effects.y * .5, aa);
                    if (outline > 0.)
                    #endif
                        surface += premultiply(sampleStrokePaint(i, slot, 2., style(slot, 8.), style(slot, 9.)), outline * i.outlineStroke.w);
                }

                UNITY_BRANCH
                if (outerCount > 0 && body < 1.)
                {
                    half4 outer = composeShadows(i, aa, uniformRadius, outerCount, true, distance);
                    surface = over(outer * (1. - body), surface);
                }

                return finishSurface(surface, i.color, clipAlpha);
            }
            ENDCG
        }
    }
}
