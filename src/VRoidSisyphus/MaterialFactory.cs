using UnityEngine;
using UnityEngine.Rendering;

namespace VRoidSisyphus
{
    public enum AlphaKind { Opaque, Cutout, Blend }

    public sealed class MaterialDesc
    {
        public string Name;
        public Color Color = Color.white;
        public Texture2D MainTex;
        public int MainTexIndex = -1;
        public Texture2D EmissionTex;
        public Color Emission = Color.black;
        public AlphaKind Alpha;
        public float Cutoff = 0.5f;
        public bool DoubleSided;
    }

    public enum ShadingMode
    {
        /// <summary>Lit shader of whatever render pipeline the game uses.</summary>
        Lit,
        /// <summary>Flat, unlit look (closest to VRoid Studio's preview).</summary>
        Unlit,
        /// <summary>Copy Sisyphus' own material and only swap its texture.</summary>
        CopySisyphusMaterial
    }

    /// <summary>
    /// The game does not ship VRM's MToon shader, so VRM materials are recreated with
    /// shaders the game already contains.
    /// </summary>
    public sealed class MaterialFactory
    {
        readonly ShadingMode mode;
        readonly Material template;
        readonly float smoothness;
        Shader lit, unlit, unlitCutout, unlitBlend;
        public ShadingMode Mode { get { return mode; } }
        public Material Template { get { return template; } }
        public float Smoothness { get { return smoothness; } }
        bool urp;

        public MaterialFactory(ShadingMode mode, Material template, float smoothness)
        {
            this.mode = mode;
            this.template = template;
            this.smoothness = smoothness;

            bool srp = GraphicsSettings.currentRenderPipeline != null;
            string templateShader = template != null && template.shader != null ? template.shader.name : "";
            if (srp || templateShader.StartsWith("Universal Render Pipeline") || templateShader.StartsWith("Shader Graphs"))
            {
                lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Simple Lit");
                unlit = Shader.Find("Universal Render Pipeline/Unlit");
                unlitCutout = unlitBlend = unlit;
                urp = lit != null || unlit != null;
                if (!urp)
                {
                    // HDRP or a custom SRP
                    lit = Shader.Find("HDRP/Lit");
                    unlit = Shader.Find("HDRP/Unlit");
                    unlitCutout = unlitBlend = unlit;
                }
            }
            if (lit == null && unlit == null)
            {
                lit = Shader.Find("Standard");
                unlit = Shader.Find("Unlit/Texture");
                unlitCutout = Shader.Find("Unlit/Transparent Cutout") ?? unlit;
                unlitBlend = Shader.Find("Unlit/Transparent") ?? unlitCutout;
            }
            Plugin.Log.LogInfo("Shaders: pipeline=" + (srp ? (urp ? "URP" : "SRP") : "Built-in") +
                               " lit=" + (lit ? lit.name : "none") + " unlit=" + (unlit ? unlit.name : "none") +
                               " sisyphus=" + (templateShader.Length > 0 ? templateShader : "none"));
        }

        public bool SupportsCulling(Material m)
        {
            return m != null && m.HasProperty("_Cull");
        }

        public Material Create(MaterialDesc d)
        {
            Shader shader = null;
            bool useTemplate = false;
            switch (mode)
            {
                case ShadingMode.Unlit:
                    shader = d.Alpha == AlphaKind.Blend ? unlitBlend : d.Alpha == AlphaKind.Cutout ? unlitCutout : unlit;
                    if (shader == null) shader = lit;
                    break;
                case ShadingMode.CopySisyphusMaterial:
                    useTemplate = template != null;
                    break;
                default:
                    shader = lit ?? unlit;
                    break;
            }
            if (shader == null && !useTemplate) useTemplate = template != null;

            Material m;
            if (useTemplate) m = new Material(template);
            else if (shader != null) m = new Material(shader);
            else m = new Material(Shader.Find("Hidden/InternalErrorShader"));
            m.name = "VRoid_" + d.Name;

            // textures & colour under every common property name
            SetTex(m, "_BaseMap", d.MainTex);
            SetTex(m, "_MainTex", d.MainTex);
            SetTex(m, "_BaseColorMap", d.MainTex); // HDRP
            SetColor(m, "_BaseColor", d.Color);
            SetColor(m, "_Color", d.Color);
            if (useTemplate)
            {
                // remove details from Sisyphus' material that would not match the avatar's UVs
                SetTex(m, "_BumpMap", null);
                SetTex(m, "_NormalMap", null);
                SetTex(m, "_OcclusionMap", null);
                SetTex(m, "_MetallicGlossMap", null);
                SetTex(m, "_DetailAlbedoMap", null);
                SetTex(m, "_EmissionMap", null);
                SetColor(m, "_EmissionColor", Color.black);
            }

            SetFloat(m, "_Smoothness", smoothness);
            SetFloat(m, "_Glossiness", smoothness);
            SetFloat(m, "_GlossMapScale", smoothness);
            SetFloat(m, "_Metallic", 0f);
            SetFloat(m, "_EnvironmentReflections", 0f);
            m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            m.EnableKeyword("_GLOSSYREFLECTIONS_OFF");

            if (d.EmissionTex != null || d.Emission.maxColorComponent > 0.001f)
            {
                SetTex(m, "_EmissionMap", d.EmissionTex);
                SetColor(m, "_EmissionColor", d.EmissionTex != null && d.Emission.maxColorComponent < 0.001f ? Color.white : d.Emission);
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }

            SetFloat(m, "_Cull", d.DoubleSided ? (float)CullMode.Off : (float)CullMode.Back);
            SetFloat(m, "_CullMode", d.DoubleSided ? (float)CullMode.Off : (float)CullMode.Back);

            switch (d.Alpha)
            {
                case AlphaKind.Cutout: MakeCutout(m, d.Cutoff); break;
                case AlphaKind.Blend: MakeTransparent(m); break;
                default: MakeOpaque(m); break;
            }
            return m;
        }

        static void MakeOpaque(Material m)
        {
            SetFloat(m, "_Surface", 0);
            SetFloat(m, "_AlphaClip", 0);
            SetFloat(m, "_Mode", 0);
            m.DisableKeyword("_ALPHATEST_ON");
            m.DisableKeyword("_ALPHABLEND_ON");
            m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
        }

        static void MakeCutout(Material m, float cutoff)
        {
            SetFloat(m, "_Surface", 0);
            SetFloat(m, "_AlphaClip", 1);
            SetFloat(m, "_AlphaCutoffEnable", 1); // HDRP
            SetFloat(m, "_Mode", 1);
            SetFloat(m, "_Cutoff", cutoff);
            SetFloat(m, "_AlphaCutoff", cutoff);
            SetFloat(m, "_SrcBlend", (float)BlendMode.One);
            SetFloat(m, "_DstBlend", (float)BlendMode.Zero);
            SetFloat(m, "_ZWrite", 1);
            m.EnableKeyword("_ALPHATEST_ON");
            m.DisableKeyword("_ALPHABLEND_ON");
            m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "TransparentCutout");
            m.renderQueue = (int)RenderQueue.AlphaTest;
        }

        static void MakeTransparent(Material m)
        {
            SetFloat(m, "_Surface", 1);
            SetFloat(m, "_SurfaceType", 1); // HDRP
            SetFloat(m, "_Blend", 0);
            SetFloat(m, "_Mode", 2);
            SetFloat(m, "_AlphaClip", 0);
            SetFloat(m, "_SrcBlend", (float)BlendMode.SrcAlpha);
            SetFloat(m, "_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            SetFloat(m, "_SrcBlendAlpha", (float)BlendMode.One);
            SetFloat(m, "_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            SetFloat(m, "_ZWrite", 0);
            m.DisableKeyword("_ALPHATEST_ON");
            m.EnableKeyword("_ALPHABLEND_ON");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.renderQueue = (int)RenderQueue.Transparent;
        }

        static void SetTex(Material m, string name, Texture t) { if (m.HasProperty(name)) m.SetTexture(name, t); }
        static void SetColor(Material m, string name, Color c) { if (m.HasProperty(name)) m.SetColor(name, c); }
        static void SetFloat(Material m, string name, float v) { if (m.HasProperty(name)) m.SetFloat(name, v); }
    }
}
