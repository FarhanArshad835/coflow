namespace Coflow.Core;

/// <summary>
/// The limits of the click rules. Distances are in hand sizes (wrist to middle knuckle), times in seconds. HandPointer says what each one
/// is for. Trained in 24 rounds on the owner's own
/// recorded lessons and on simulated movements, each round checked on others it had not seen (--hand-tune in the checks).
public sealed class HandTuning
{
    public double Closed { get; set; } = 0.2654;
    public double Opened { get; set; } = 0.42;
    public double Fell { get; set; } = 0.3806;
    public double Part { get; set; } = 0.13;
    public double Relaxed { get; set; } = 0.27;
    public double ArmTime { get; set; } = 0.2271;
    public double ArmSpeed { get; set; } = 1.6739;
    public double LostGrace { get; set; } = 0.3;
    public double DragStart { get; set; } = 0.115;
    public double Drifting { get; set; } = 0.4433;
    public double Slack { get; set; } = 0.006;
    public double DoubleClick { get; set; } = 0.6;
    public double RestStep { get; set; } = 2.5;
    public double Fist { get; set; } = 0.95;
    public double Folding { get; set; } = 0.15;
    public double Folded { get; set; } = 0.98;
    public double Kept { get; set; } = 0.6;
    public double LetGoRoom { get; set; } = 0.4164;
    public double Leap { get; set; } = 0.55;
    public double Readier { get; set; } = 0.07;
    public double Decisive { get; set; } = 0.5686;
    public double Meant { get; set; } = 0.13;
    public double Again { get; set; } = 1.4358;
    public double Easier { get; set; } = 0.0575;
    public double TapNear { get; set; } = 0.32;
    public double TapFell { get; set; } = 0.25;
    public double SmallPart { get; set; } = 0.62;
    public double SmallFell { get; set; } = 0.1;
    public double AimPart { get; set; } = 0.72;
    public double AimFell { get; set; } = 0.09;
    public double AimQuick { get; set; } = 0.08;
    public double AimTime { get; set; } = 2.5;
    public double Bounce { get; set; } = 0.06;
    public double Quick { get; set; } = 0.1;
    public double LeftRoom { get; set; } = 0.055;
    public double LetGoShare { get; set; } = 0.6695;
    public double LetGoLeast { get; set; } = 0.0512;
    public double LetGoFlick { get; set; } = 0.122;
    public double Vote { get; set; } = 0.4;
    public double NearMiss { get; set; } = 0.12;
    public double StillBy { get; set; } = 0.12;
    public double Touching { get; set; } = 0.14;
    /// <summary>Letting go without really opening: this share of the way apart, but never less than SoftLeast, and it has to last SoftTime. 9 is off.</summary>
    public double SoftShare { get; set; } = 0.1398;
    public double SoftLeast { get; set; } = 0.0494;
    public double SoftTime { get; set; } = 0.092;
    /// <summary>Fingers wobble as they part. This soon after a click the next one needs them to have been this far apart in between. 0 is off.</summary>
    public double WobbleTime { get; set; } = 0.4178;
    public double WobbleWide { get; set; } = 0.3;
    /// <summary>How much of the owner's own closed gap, learned from their clicks, moves the limit for a touch. 0 is off, 1 all of it.</summary>
    public double Personal { get; set; } = 1;
    /// <summary>
    /// A resting gap and a loose pinch measure the same, so a distance alone cannot tell them apart. A quick step down from where these
    /// fingers just rested may be a pinch up to StepLimit: to StepPart of the resting gap, by StepFell at least. It counts only when the
    /// fingers part again within StepTime, or really touch. Fingers that stay there have only relaxed. StepLimit 0 is off.
    /// </summary>
    public double StepLimit { get; set; } = 0.4;
    public double StepPart { get; set; } = 0.62;
    public double StepFell { get; set; } = 0.18;
    public double StepSpeed { get; set; } = 1.5;
    public double StepTime { get; set; } = 0.45;
    /// <summary>Fingers that snap together this fast (hand sizes a second) mean it: the limit is this much wider for them. 0 is off.</summary>
    public double SwiftSpeed { get; set; } = 3.7699;
    public double SwiftEasier { get; set; } = 0.02;
    /// <summary>A thumb that hovers near the finger creeps; a pinch snaps. Never faster than this in the last third of a second: the limit is that much stricter, so the fingers must really touch. 0 is off.</summary>
    public double SlowSpeed { get; set; } = 2.6079;
    public double SlowStricter { get; set; } = 0.0619;
    /// <summary>An index finger that points at the camera looks short, and near the thumb when it is not. Shorter than this share of the middle finger's palm: the limit is that much stricter. 0 is off.</summary>
    public double ShortFinger { get; set; } = 0.5;
    public double ShortStricter { get; set; } = 0.0469;
    /// <summary>Within this time after the fingers met, one or two open pictures are a mistake of the camera and no letting go. 0 is off.</summary>
    public double Glitch { get; set; } = 0;
    /// <summary>
    /// Many people steer with thumb and finger almost touching, so their pinch is only a small squeeze: from 0.26 to 0.20, and open again.
    /// Only over a button and with a hand at rest: two pictures below DipNear, below DipPart of the resting gap and DipFell under it.
    /// It clicks when the fingers are back above where they rested, within DipTime. Nothing is heard or shown until then. DipPart 0 is off.
    /// </summary>
    public double DipPart { get; set; } = 0.8;
    public double DipFell { get; set; } = 0.055;
    public double DipNear { get; set; } = 0.25;
    public double DipTime { get; set; } = 1.2;
    /// <summary>One picture in which the fingers are this much further apart than in the ones before and after it was misread. 0 is off.</summary>
    public double Spike { get; set; } = 0.25;
    /// <summary>1: right after a click the fingers count as open again only when two pictures say so.</summary>
    public double WobbleTwice { get; set; } = 1;
    /// <summary>Fingers that met for less than this, by a hand that went FlashFar hand sizes from just before until they parted, were misread and not pinched: people stop to click. A pinch only pushes the hand a little, and it comes back. 0 is off.</summary>
    public double FlashTime { get; set; } = 0.12;
    public double FlashFar { get; set; } = 0.3;
    public double LongPress { get; set; } = 2.0;
    public double Drift { get; set; } = 0.2404;
    public double LeftTouch { get; set; } = 0.22;
}
