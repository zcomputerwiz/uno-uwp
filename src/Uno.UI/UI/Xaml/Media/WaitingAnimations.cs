// Copyright 2026 WineExplorer contributors
// SPDX-License-Identifier: Apache-2.0

#nullable enable

using System;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Uno.UI.Composition;

namespace Microsoft.UI.Xaml.Media;

/// <summary>
/// Animations started on a visual that is not in a window yet. The system compositor runs those too: they end on time, and a
/// CompositionScopedBatch that waits for them completes. Uno's compositor runs an animation on the frames of its visual's window
/// and leaves out one without a window, although the batch counts it. XamlShim tells of the animations an application starts.
/// </summary>
internal static class WaitingAnimations
{
	private sealed class Entry(CompositionObject host)
	{
		public readonly CompositionObject Host = host;
		public DispatcherQueueTimer? Timer; // nothing else keeps it
	}

	// Weak: an endless animation of a visual that never gets a window would stay here.
	private static readonly ConditionalWeakTable<CompositionAnimation, Entry> _waiting = new();
	private static bool _mayHaveWaiting;

	/// <summary>
	/// Right after host.StartAnimation(..., animation). Until its visual is in a window the animation has no frames that evaluate
	/// it, so it gets no values in between, only a timer for its end.
	/// </summary>
	internal static void Add(CompositionAnimation animation, CompositionObject host)
	{
		if (animation is not KeyFrameAnimation || animation.StartedObjectCount == 0 || !CanHaveWindow(host) || TargetOf(host) is not null)
		{
			return;
		}

		_waiting.AddOrUpdate(animation, new Entry(host));
		_mayHaveWaiting = true;
		Evaluate(animation); // its time starts with the first evaluation
	}

	private static bool CanHaveWindow(CompositionObject host) => host is Visual or CompositionPropertySet { Owner: Visual };

	private static ICompositionTarget? TargetOf(CompositionObject host) => host switch
	{
		Visual visual => visual.CompositionTarget,
		CompositionPropertySet { Owner: Visual owner } => owner.CompositionTarget,
		_ => null,
	};

	private static void Evaluate(CompositionAnimation animation)
	{
		if (!_waiting.TryGetValue(animation, out var entry))
		{
			return; // its visual is in a window now
		}

		if (animation.StartedObjectCount > 0)
		{
			animation.RaiseAnimationFrame();
		}

		if (animation.StartedObjectCount == 0)
		{
			_waiting.Remove(animation); // it ended, or was stopped
			return;
		}

		// An endless or paused one has no end to wait for.
		if (animation is KeyFrameAnimation { IsPaused: false } keyFrameAnimation && keyFrameAnimation.Remaining is var remaining &&
			remaining < TimeSpan.FromDays(1) && DispatcherQueue.GetForCurrentThread() is { } queue)
		{
			entry.Timer = queue.CreateTimer();
			entry.Timer.Interval = remaining + TimeSpan.FromMilliseconds(1);
			entry.Timer.IsRepeating = false;
			entry.Timer.Tick += (_, _) => Evaluate(animation);
			entry.Timer.Start();
		}
	}

	/// <summary>Before a window's frame: the waiting animations whose visuals are in that window now run as all others.</summary>
	internal static void Run(ICompositionTarget target)
	{
		if (!_mayHaveWaiting)
		{
			return;
		}

		_mayHaveWaiting = false;
		foreach (var (animation, entry) in _waiting)
		{
			if (animation.StartedObjectCount > 0 && TargetOf(entry.Host) != target)
			{
				_mayHaveWaiting = true;
				continue;
			}

			entry.Timer?.Stop();
			_waiting.Remove(animation);
			if (animation.StartedObjectCount > 0)
			{
				entry.Host.Compositor.RegisterAnimation(animation, entry.Host);
			}
		}
	}
}
