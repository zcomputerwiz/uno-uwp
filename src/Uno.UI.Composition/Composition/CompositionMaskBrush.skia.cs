// Modified by WineExplorer contributors, 2026 (Apache License 2.0, section 4(b)); see WINEEXPLORER-CHANGES.md.
#nullable enable

using Uno.UI.Composition;
using Uno.UI.Composition.Drawing;
using Windows.Foundation;

namespace Microsoft.UI.Composition
{
	public partial class CompositionMaskBrush : CompositionBrush
	{
		internal override bool RequiresRepaintOnEveryFrame => Source is not null && Mask is not null && (Source.RequiresRepaintOnEveryFrame || Mask.RequiresRepaintOnEveryFrame);
		internal override float DamageRegionSamplingMargin => global::System.Math.Max(Source?.DamageRegionSamplingMargin ?? 0, Mask?.DamageRegionSamplingMargin ?? 0);

		internal override bool TryPaint(IDrawingSession session, float opacity, Rect bounds)
		{
			if (Source is null || Mask is null)
			{
				return true;
			}

			// The first SaveLayer + Clear creates a clean offscreen surface for the source, without having to
			// manage an SKSurface ourselves. The second layer with DstIn keeps only the source pixels covered
			// by the mask's alpha, producing the masking effect. Layer paints are opaque (alpha only modulates).
			// Clipped first: a layer is as large as what the clip leaves of the window, not the window.
			session.Save();
			session.ClipRect(bounds);
			session.SaveLayer();
			session.Clear(global::Microsoft.UI.Colors.Transparent);
			Source.TryPaint(session, opacity, bounds);
			session.SaveLayerMask();
			// The opacity is in the source already.
			Mask.TryPaint(session, 1.0f, bounds);
			session.Restore();
			session.Restore();
			session.Restore();
			return true;
		}

		internal override bool CanPaint() => (Source?.CanPaint() ?? false) || (Mask?.CanPaint() ?? false);
	}
}
