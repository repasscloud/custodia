using Custodia.Domain.Common;

namespace Custodia.Domain.Labels;

public enum LabelCode { Qr, Code128, Both }
public enum LabelPaper { Roll, A4, Letter }
public enum LabelLine { Name, SerialNumber, Category, Location, Department, Model }

/// <summary>Sizes are in millimetres. Roll printers get one label per page; sheets get a grid.</summary>
public sealed class LabelTemplate : MutableEntity
{
    private LabelTemplate() { }
    public LabelTemplate(Guid organisationId, string name) => (OrganisationId, Name) = (organisationId, Guard.Required(name, "Name", 100));

    public string Name { get; private set; } = "";
    public LabelCode Code { get; private set; }
    public LabelPaper Paper { get; private set; }
    public decimal Width { get; private set; } = 50;
    public decimal Height { get; private set; } = 25;
    public int Columns { get; private set; } = 1;
    public int Rows { get; private set; } = 1;
    public decimal MarginLeft { get; private set; }
    public decimal MarginTop { get; private set; }
    public decimal GapX { get; private set; }
    public decimal GapY { get; private set; }
    /// <summary>Printed at the top, such as "Property of Example Ltd".</summary>
    public string? Heading { get; private set; }
    public List<string> Lines { get; private set; } = [];

    public (decimal Width, decimal Height) PageSize => Paper switch
    {
        LabelPaper.A4 => (210, 297), LabelPaper.Letter => (215.9m, 279.4m), _ => (Width, Height),
    };
    public int PerPage => Columns * Rows;

    public void Update(string name, LabelCode code, string? heading, IEnumerable<LabelLine> lines)
    {
        Name = Guard.Required(name, "Name", 100);
        Code = code;
        Heading = Guard.Optional(heading, "Heading", 100);
        Lines = lines.Distinct().Select(l => l.ToString()).ToList();
        if (Lines.Count > 4) throw new DomainException("A label can show at most 4 extra lines.", "Lines");
    }

    public void Layout(LabelPaper paper, decimal width, decimal height, int columns, int rows, decimal marginLeft, decimal marginTop, decimal gapX, decimal gapY)
    {
        if (width is < 15 or > 200) throw new DomainException("Width must be between 15 and 200 mm.", "Width");
        if (height is < 8 or > 200) throw new DomainException("Height must be between 8 and 200 mm.", "Height");
        if (marginLeft is < 0 or > 100 || marginTop is < 0 or > 100 || gapX is < 0 or > 100 || gapY is < 0 or > 100)
            throw new DomainException("Margins and gaps must be between 0 and 100 mm.", "Margins");
        if (paper == LabelPaper.Roll) (columns, rows, marginLeft, marginTop, gapX, gapY) = (1, 1, 0, 0, 0, 0);
        if (columns is < 1 or > 20 || rows is < 1 or > 60) throw new DomainException("Use 1 to 20 columns and 1 to 60 rows.", "Columns");
        (Paper, Width, Height, Columns, Rows, MarginLeft, MarginTop, GapX, GapY) = (paper, width, height, columns, rows, marginLeft, marginTop, gapX, gapY);
        // Half a millimetre of tolerance, because label makers round their published sizes.
        if (marginLeft + columns * width + (columns - 1) * gapX > PageSize.Width + 0.5m || marginTop + rows * height + (rows - 1) * gapY > PageSize.Height + 0.5m)
            throw new DomainException("The labels do not fit on the page.", "Columns");
    }
}
