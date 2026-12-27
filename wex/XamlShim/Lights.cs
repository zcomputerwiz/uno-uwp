// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The light sources of Windows.UI.Composition (AmbientLight, DistantLight, PointLight, SpotLight), which light the visuals named as their targets: kept
// with their values and not drawn, since Uno's compositor has no lighting. A visual without light sources is drawn in its own colours, and so it is here.
using System.Numerics;
using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

/* the properties of all of them; each class's interfaces ask for its own */
public sealed class OwnLight(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    public OwnVisuals Targets { get; } = new(compositor);
    public OwnVisuals ExclusionsFromTargets { get; } = new(compositor);
    public bool IsEnabled { get; set; } = true;
    public Muc.Visual? CoordinateSpace { get; set; }

    /* Windows' defaults, as documented: white light of full strength that does not grow weaker */
    static readonly Windows.UI.Color white = Windows.UI.Color.FromArgb(255, 255, 255, 255);
    public Windows.UI.Color Color { get; set; } = white;
    public Windows.UI.Color InnerConeColor { get; set; } = white;
    public Windows.UI.Color OuterConeColor { get; set; } = white;
    public float Intensity { get; set; } = 1;
    public float InnerConeIntensity { get; set; } = 1;
    public float OuterConeIntensity { get; set; } = 1;
    public Vector3 Offset { get; set; }
    public Vector3 Direction { get; set; } = new(0, 0, -1);
    public float ConstantAttenuation { get; set; } = 1;
    public float LinearAttenuation { get; set; }
    public float QuadraticAttenuation { get; set; }
    public float MinAttenuationCutoff { get; set; }
    public float MaxAttenuationCutoff { get; set; } = float.MaxValue;
    public float InnerConeAngle { get; set; }
    public float OuterConeAngle { get; set; }
    public float InnerConeAngleInDegrees { get => InnerConeAngle * 180 / MathF.PI; set => InnerConeAngle = value * MathF.PI / 180; }
    public float OuterConeAngleInDegrees { get => OuterConeAngle * 180 / MathF.PI; set => OuterConeAngle = value * MathF.PI / 180; }
}

/* VisualUnorderedCollection */
public sealed class OwnVisuals(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    readonly HashSet<Muc.Visual> visuals = [];
    public int Count => visuals.Count;
    public void Add(Muc.Visual newVisual) => visuals.Add(newVisual);
    public void Remove(Muc.Visual visual) => visuals.Remove(visual);
    public void RemoveAll() => visuals.Clear();
}

public unsafe partial class UI_Composition_CompositionLight
{
    static int Give(OwnVisuals visuals, IntPtr* result)
    {
        *result = Ccw.Get(Ccw.Wrap(visuals, () => new UI_Composition_VisualUnorderedCollection { UnoObject = visuals }), Iids.UI_Composition_IVisualUnorderedCollection);
        return 0;
    }

    int IUI_Composition_ICompositionLight_Abi.get_Targets(IntPtr* result) => Give(((OwnLight)UnoObject!).Targets, result);
    int IUI_Composition_ICompositionLight2_Abi.get_ExclusionsFromTargets(IntPtr* result) => Give(((OwnLight)UnoObject!).ExclusionsFromTargets, result);
}

public unsafe partial class UI_Composition_Compositor
{
    int Light<T>(Guid iid, IntPtr* result) where T : ShimObject, new()
    {
        if (Ccw.Tracing) Ccw.Log($"{typeof(T).Name["UI_Composition_".Length..]}: kept, not drawn");
        return Give<T>(new OwnLight((Muc.Compositor)UnoObject!), iid, result);
    }

    int IUI_Composition_ICompositor2_Abi.CreateAmbientLight(IntPtr* result) => Light<UI_Composition_AmbientLight>(Iids.UI_Composition_IAmbientLight, result);
    int IUI_Composition_ICompositor2_Abi.CreateDistantLight(IntPtr* result) => Light<UI_Composition_DistantLight>(Iids.UI_Composition_IDistantLight, result);
    int IUI_Composition_ICompositor2_Abi.CreatePointLight(IntPtr* result) => Light<UI_Composition_PointLight>(Iids.UI_Composition_IPointLight, result);
    int IUI_Composition_ICompositor2_Abi.CreateSpotLight(IntPtr* result) => Light<UI_Composition_SpotLight>(Iids.UI_Composition_ISpotLight, result);
}
