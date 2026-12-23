using UILayout;

namespace NamCapture
{
    public enum ECaptureButtonState
    {
        /// <summary>Clicking it starts a capture.</summary>
        Ready,
        /// <summary>Something is missing, or a model is being trained.</summary>
        Unavailable,
        /// <summary>Waiting for the project to play, or recording: clicking it cancels.</summary>
        Capturing
    }

    /// <summary>
    /// The button everything else is there for: filled with a color that shows from a distance whether a capture is on.
    /// </summary>
    public class CaptureButton : TextButton
    {
        // The logo's
        static readonly UIColor ReadyColor = new UIColor(20, 181, 219);

        // A muted red, not to look like an alarm, and dark enough for the white text on it
        static readonly UIColor CapturingColor = new UIColor(165, 85, 85);

        static readonly UIColor ReadyTextColor = new UIColor(16, 18, 22);

        const float PressedBrightness = 0.75f;

        ECaptureButtonState state;

        public CaptureButton()
            : base("Capture")
        {
            TextColor = ReadyTextColor;
        }

        public ECaptureButtonState State
        {
            get { return state; }

            set
            {
                if (state == value)
                    return;

                state = value;

                UITheme theme = Layout.Current.Theme;

                switch (state)
                {
                    case ECaptureButtonState.Ready:
                        Text = "Capture";
                        TextColor = ReadyTextColor;
                        break;

                    case ECaptureButtonState.Capturing:
                        Text = "Cancel";
                        TextColor = UIColor.White;
                        break;

                    default:
                        Text = "Capture";
                        TextColor = theme.MutedText * 0.7f;
                        break;
                }

                UpdateColors();
            }
        }

        // Also called by the base class's constructor
        protected override void UpdateColors()
        {
            UITheme theme = Layout.Current.Theme;

            if (state == ECaptureButtonState.Unavailable)
            {
                Frame.FillColor = theme.Surface;
                Frame.BorderColor = theme.Border;

                return;
            }

            UIColor color = (state == ECaptureButtonState.Capturing) ? CapturingColor : ReadyColor;

            Frame.FillColor = IsPressed ? Darken(color) : color;
            Frame.BorderColor = IsMouseOver ? UIColor.White : color;
        }

        static UIColor Darken(UIColor color)
        {
            return new UIColor((int)(color.R * PressedBrightness), (int)(color.G * PressedBrightness), (int)(color.B * PressedBrightness));
        }
    }
}
