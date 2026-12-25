// Copyright 2026 WineExplorer contributors
// SPDX-License-Identifier: Apache-2.0

#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Uno.Foundation.Logging;
using Uno.UI.Composition;

namespace Microsoft.UI.Xaml.Media;

/// <summary>
/// Animations started on a visual that is not in a window yet. The system compositor runs those too: they end on time, and a
/// CompositionScopedBatch that waits for them completes. Uno's compositor runs an animation on the frames of its visual's window
/// and leaves out one without a window, although the batch counts it. XamlShim tells of the animations an application starts.
/// </summary>
internal static class WaitingAnimations
{
	private sealed class Entry
	{
		public readonly List<CompositionObject> Hosts = new(); // one animation can be started on several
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

		if (!_waiting.TryGetValue(animation, out var entry))
		{
			_waiting.Add(animation, entry = new Entry());
		}

		if (!entry.Hosts.Contains(host))
		{
			entry.Hosts.Add(host);
		}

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

		entry.Timer?.Stop();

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
			try
			{
				Run(animation, entry, target);
			}
			catch (Exception e)
			{
				// One that fails must not take the frame and the others with it.
				_waiting.Remove(animation);
				if (typeof(WaitingAnimations).Log().IsEnabled(LogLevel.Error))
				{
					typeof(WaitingAnimations).Log().Error("An animation that waited for its window does not run.", e);
				}
			}
		}
	}

	private static void Run(CompositionAnimation animation, Entry entry, ICompositionTarget target)
	{
		var host = entry.Hosts.Find(waiting => TargetOf(waiting) == target);
		if (animation.StartedObjectCount > 0 && host is null)
		{
			_mayHaveWaiting = true;
			return;
		}

		entry.Timer?.Stop();
		_waiting.Remove(animation);

		// AnimationController.Resume registers a paused one.
		if (animation.StartedObjectCount > 0 && host is not null && animation is not KeyFrameAnimation { IsPaused: true })
		{
			// The compositor takes an animation once, and throws for the second time: this one may run already, started on another
			// visual that is in a window. Its frames evaluate it for all its visuals. For one it does not know, unregistering does nothing.
			host.Compositor.UnregisterAnimation(animation, host);
			host.Compositor.RegisterAnimation(animation, host);
		}
	}
}
