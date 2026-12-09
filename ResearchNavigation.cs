namespace SE2TARIAN;

internal enum ResearchSection { Propulsion, Power, Storage, Mining, Production, Weapons, Colony, HandTools, Careers, Orders, Skills }

internal sealed class ResearchNavigation
{
    public bool IsOpen { get; private set; }
    public bool InSection { get; private set; }
    public ResearchSection Selected { get; private set; }
    private double? _firstTap;

    public void Select(ResearchSection section)
    {
        Selected = section;
        IsOpen = true;
        InSection = true;
        _firstTap = null;
    }

    public void Close()
    {
        IsOpen = false;
        InSection = false;
        _firstTap = null;
        _openingTap = false;
    }

    private static readonly int SectionCount = Enum.GetValues<ResearchSection>().Length;

    public void Advance(int presses) =>
        Selected = (ResearchSection)(((int)Selected + presses % SectionCount) % SectionCount);

    public void Update(int presses, double now)
    {
        if (_firstTap is double first && now - first > 0.4)
        {
            _firstTap = null;
            if (_openingTap)
                _openingTap = false;
            else if (InSection)
                InSection = false;
            else
                Close();
        }
        for (int i = 0; i < presses; i++)
        {
            if (!IsOpen)
            {
                IsOpen = true;
                _firstTap = now;
                // The opening tap can also be the first tap of a double tap.
                _openingTap = true;
            }
            else if (_firstTap.HasValue)
            {
                InSection = !InSection;
                _firstTap = null;
                _openingTap = false;
            }
            else
            {
                _firstTap = now;
                _openingTap = false;
            }
        }
    }

    private bool _openingTap;
}
