namespace BadCityPlanner.Editor.Viewport;

/// <summary>
/// Written for both desktop GL 3.3 and GLES 3.0, because Avalonia on Windows runs GLES through ANGLE.
/// The version header is added when compiling.
/// </summary>
internal static class Shaders
{
    /// <summary>Haze over distance, shared by everything in the world.</summary>
    private const string Fog = """
        uniform vec3 uEye;
        uniform float uFogDistance;
        const vec3 HORIZON = vec3(0.95, 0.77, 0.73);
        vec3 fogged(vec3 color, vec3 world) {
            if (uFogDistance <= 0.0) return color;
            float f = length(world - uEye) / uFogDistance;
            return mix(color, HORIZON, 1.0 - exp(-f * f));
        }
        """;

    /// <summary>Sun and sky, shared by everything solid.</summary>
    private const string Light = """
        vec3 lit(vec3 color, vec3 normal) {
            float sun = max(dot(normal, normalize(vec3(0.45, 0.75, 0.35))), 0.0);
            vec3 ambient = mix(vec3(0.42, 0.38, 0.42), vec3(0.52, 0.55, 0.66), normal.y * 0.5 + 0.5);
            return color * (ambient + sun * vec3(0.62, 0.55, 0.46));
        }
        """;

    public const string FullscreenVertex = """
        out vec2 vUv;
        void main() {
            vUv = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
            gl_Position = vec4(vUv * 2.0 - 1.0, 1.0, 1.0);
        }
        """;

    public const string SkyFragment = """
        in vec2 vUv;
        uniform float uHorizon;
        out vec4 oColor;
        void main() {
            float t = clamp((vUv.y * 2.0 - 1.0 - uHorizon) / 1.4, 0.0, 1.0);
            oColor = vec4(mix(vec3(0.95, 0.77, 0.73), vec3(0.36, 0.45, 0.78), sqrt(t)), 1.0);
        }
        """;

    public const string CopyFragment = """
        in vec2 vUv;
        uniform sampler2D uImage;
        out vec4 oColor;
        void main() { oColor = vec4(texture(uImage, vUv).rgb, 1.0); }
        """;

    public const string FlatVertex = """
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec4 aColor;
        uniform mat4 uViewProjection;
        out vec3 vWorld;
        out vec4 vColor;
        void main() {
            vWorld = aPosition;
            vColor = aColor;
            gl_Position = uViewProjection * vec4(aPosition, 1.0);
        }
        """;

    public const string FlatFragment = Fog + "\n" + """
        in vec3 vWorld;
        in vec4 vColor;
        uniform float uGridOpacity;
        uniform float uContourStep;
        out vec4 oColor;

        // Fades out when lines get closer than a few pixels, which avoids shimmering.
        float grid(vec2 p, float size) {
            vec2 cell = p / size, width = fwidth(cell);
            vec2 line = abs(fract(cell - 0.5) - 0.5) / max(width, vec2(1e-6));
            float fade = 1.0 - smoothstep(0.08, 0.3, max(width.x, width.y));
            return (1.0 - min(min(line.x, line.y), 1.0)) * fade;
        }

        void main() {
            vec3 color = vColor.rgb;
            vec2 p = vWorld.xz;
            if (vColor.a > 1.5) {
                float detail = 1.0 - smoothstep(1.0, 8.0, max(fwidth(p.x), fwidth(p.y)));
                float wave = sin(p.x * 0.21 + sin(p.y * 0.13) * 2.0) * sin(p.y * 0.27 + sin(p.x * 0.09) * 2.0);
                color += wave * 0.022 * detail;
            }
            if (vColor.a > 0.5) {
                float lines = max(grid(p, 10.0) * 0.45, grid(p, 100.0));
                color = mix(color, vec3(1.0), lines * uGridOpacity);
            }
            if (uContourStep > 0.0 && vColor.a > 0.5 && vColor.a < 1.5) {
                float level = vWorld.y / uContourStep, width = fwidth(level);
                // Not at zero: that is where hills fade into flat ground, and the line would be ragged.
                if (width < 0.4 && abs(vWorld.y) > uContourStep * 0.5) {
                    width = max(width, 1e-5);
                    float line = 1.0 - min(abs(fract(level - 0.5) - 0.5) / width, 1.0);
                    color = mix(color, vec3(0.12, 0.08, 0.18), line * 0.6);
                }
            }
            oColor = vec4(fogged(color, vWorld), 1.0);
        }
        """;

    public const string SolidVertex = """
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in mat4 iTransform;
        layout(location = 6) in vec4 iColor;
        uniform mat4 uViewProjection;
        out vec3 vWorld;
        out vec3 vNormal;
        out vec3 vLocalNormal;
        out vec3 vMetres;
        out vec4 vColor;
        void main() {
            mat3 m = mat3(iTransform);
            vec3 squared = vec3(dot(m[0], m[0]), dot(m[1], m[1]), dot(m[2], m[2]));
            vec4 world = iTransform * vec4(aPosition, 1.0);
            vWorld = world.xyz;
            vNormal = m * (aNormal / squared);
            vLocalNormal = aNormal;
            vMetres = aPosition * sqrt(squared);
            vColor = iColor;
            gl_Position = uViewProjection * world;
        }
        """;

    public const string SolidFragment = Fog + "\n" + Light + "\n" + """
        in vec3 vWorld;
        in vec3 vNormal;
        in vec3 vLocalNormal;
        in vec3 vMetres;
        in vec4 vColor;
        out vec4 oColor;

        void main() {
            vec3 color = vColor.rgb;
            vec3 normal = normalize(vNormal);
            if (vColor.a > 0.5 && vColor.a < 1.5 && abs(vLocalNormal.y) < 0.5) {
                vec2 wall = vec2(abs(vLocalNormal.x) > 0.5 ? vMetres.z : vMetres.x, vMetres.y) / vec2(3.0, 3.4);
                vec2 cell = fract(wall), blur = fwidth(wall);
                vec2 inside = smoothstep(vec2(0.2, 0.25) - blur, vec2(0.2, 0.25) + blur, cell)
                            * (1.0 - smoothstep(vec2(0.8) - blur, vec2(0.8) + blur, cell));
                float fade = 1.0 - smoothstep(0.3, 0.9, max(blur.x, blur.y));
                color = mix(color, vec3(0.20, 0.27, 0.38), inside.x * inside.y * fade * 0.85);
            }
            if (vColor.a < 1.5) color = lit(color, normal);
            oColor = vec4(fogged(color, vWorld), 1.0);
        }
        """;

    public const string ModelVertex = """
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aColor;
        layout(location = 4) in mat4 iTransform;
        layout(location = 8) in vec4 iColor;
        uniform mat4 uViewProjection;
        uniform float uObjectColor;
        out vec3 vWorld;
        out vec3 vNormal;
        out vec2 vUv;
        out vec4 vColor;
        void main() {
            mat3 m = mat3(iTransform);
            vec3 squared = vec3(dot(m[0], m[0]), dot(m[1], m[1]), dot(m[2], m[2]));
            vec4 world = iTransform * vec4(aPosition, 1.0);
            vWorld = world.xyz;
            vNormal = m * (aNormal / squared);
            vUv = aUv;
            vColor = vec4(aColor.rgb * mix(vec3(1.0), iColor.rgb, uObjectColor), aColor.a);
            gl_Position = uViewProjection * world;
        }
        """;

    public const string ModelFragment = Fog + "\n" + Light + "\n" + """
        in vec3 vWorld;
        in vec3 vNormal;
        in vec2 vUv;
        in vec4 vColor;
        uniform vec4 uColor;
        uniform vec3 uGlow;
        uniform float uCutoff;
        uniform float uTwoSided;
        uniform float uHasTexture;
        uniform sampler2D uImage;
        out vec4 oColor;

        void main() {
            vec4 color = uColor * vColor;
            if (uHasTexture > 0.5) color *= texture(uImage, vUv);
            if (color.a < uCutoff) discard;
            vec3 normal = normalize(vNormal);
            if (uTwoSided > 0.5 && !gl_FrontFacing) normal = -normal;
            oColor = vec4(fogged(lit(color.rgb, normal) + uGlow, vWorld), 1.0);
        }
        """;
}
