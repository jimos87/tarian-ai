namespace SE2TARIAN;

internal enum QraAudioPhase
{
    ScramblePending, ScramblePlaying, Countdown, SecondaryPending, SecondaryPlaying, Complete, Failed, Cancelled, SecondarySkipped
}

internal sealed class QraAudioSequence
{
    internal const int DelaySeconds = 10;
    internal QraAudioPhase Phase { get; private set; } = QraAudioPhase.ScramblePending;
    internal double SecondaryDue { get; private set; }

    internal bool Begin()
    {
        if (Phase == QraAudioPhase.ScramblePending)
            Phase = QraAudioPhase.ScramblePlaying;
        else if (Phase == QraAudioPhase.SecondaryPending)
            Phase = QraAudioPhase.SecondaryPlaying;
        else
            return false;
        return true;
    }

    internal bool Complete(double now)
    {
        if (Phase == QraAudioPhase.ScramblePlaying)
        {
            SecondaryDue = now + DelaySeconds;
            Phase = QraAudioPhase.Countdown;
        }
        else if (Phase == QraAudioPhase.SecondaryPlaying)
            Phase = QraAudioPhase.Complete;
        else
            return false;
        return true;
    }

    internal bool Advance(double now, bool inCockpit)
    {
        if (!inCockpit && (Phase is QraAudioPhase.SecondaryPending or QraAudioPhase.SecondaryPlaying ||
            Phase == QraAudioPhase.Countdown && now >= SecondaryDue))
        {
            Phase = QraAudioPhase.SecondarySkipped;
            return true;
        }
        if (Phase != QraAudioPhase.Countdown || now < SecondaryDue)
            return false;
        Phase = QraAudioPhase.SecondaryPending;
        return true;
    }

    internal void Fail() => Phase = QraAudioPhase.Failed;
    internal void Cancel() => Phase = QraAudioPhase.Cancelled;
}
