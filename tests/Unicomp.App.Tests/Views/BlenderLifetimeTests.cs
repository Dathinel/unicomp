// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Mechanics
{
    internal sealed partial class PartView : IDisposable
    {
        private CancellationTokenSource? _cyclesStop;
        private readonly TimerDouble? _previewTimer;
        public PartView() { _cyclesStop = null; _previewTimer = null; }
        public CancellationTokenSource StartEdit(string part) => BeginBlenderEdit(part);
        public void ChangePart(string? part) => CancelBlenderIfPartChanged(part);
        private sealed class TimerDouble
        {
            public bool Stopped { get; private set; }
            public void Stop() => Stopped = true;
        }
    }
}

namespace Unicomp.App.Tests.Views
{
    public sealed class BlenderLifetimeTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("otra")]
        public void Closing_or_changing_the_part_cancels_Blender(string? next)
        {
            var view = new Unicomp.App.Views.Mechanics.PartView();
            using var stop = view.StartEdit("pieza");
            try
            {
                view.ChangePart("pieza");
                Assert.False(stop.IsCancellationRequested);
                view.ChangePart(next);
                Assert.True(stop.IsCancellationRequested);
            }
            finally { view.Dispose(); }
        }

        [Fact]
        public void App_disposal_cancels_Blender_and_a_second_edit_is_rejected()
        {
            var view = new Unicomp.App.Views.Mechanics.PartView();
            using var stop = view.StartEdit("pieza");
            Assert.Throws<InvalidOperationException>(() => view.StartEdit("pieza"));
            view.Dispose();
            Assert.True(stop.IsCancellationRequested);
        }
    }
}
