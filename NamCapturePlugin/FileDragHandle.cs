// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Numerics;
using UILayout;

namespace NamCapture
{
    /// <summary>
    /// Something to drag a file out by. It only notices the drag: the owner starts it (<see cref="TakeDrag"/>) between frames,
    /// as other plugins can draw while it goes on.
    /// </summary>
    public class FileDragHandle : FrameButton
    {
        // As UILayout's own drags
        const float DragDistance = 5;

        bool dragWanted;

        public FileDragHandle(string text)
            : base(new TextBlock(text)
            {
                HorizontalAlignment = EHorizontalAlignment.Center,
                VerticalAlignment = EVerticalAlignment.Center,
                Margin = new LayoutPadding(9, 0)
            })
        {
        }

        /// <summary>Returns true once for each drag that started here.</summary>
        public bool TakeDrag()
        {
            bool wanted = dragWanted;

            dragWanted = false;

            return wanted;
        }

        public override bool HandleTouch(in Touch touch)
        {
            switch (touch.TouchState)
            {
                case ETouchState.Pressed:
                    CaptureTouch(touch);
                    break;

                case ETouchState.Moved:
                    if (HaveTouchCapture && (Vector2.Distance(TouchCaptureStartPosition, touch.Position) > DragDistance))
                    {
                        // The drag takes the mouse from here
                        ReleaseTouch();

                        dragWanted = true;
                    }
                    break;

                case ETouchState.Released:
                case ETouchState.Invalid:
                    if (HaveTouchCapture)
                        ReleaseTouch();
                    break;
            }

            return true;
        }
    }
}
