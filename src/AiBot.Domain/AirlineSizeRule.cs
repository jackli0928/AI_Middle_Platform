namespace AiBot.Domain;

public sealed class AirlineSizeRule
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public string AirlineCode { get; private set; } = "";
    public string AircraftType { get; private set; } = "";
    public string AircraftCategory { get; private set; } = "unspecified";
    public string Origin { get; private set; } = "";
    public string Destination { get; private set; } = "";
    public string FlightNumber { get; private set; } = "";
    public string Compartment { get; private set; } = "";
    public string LimitType { get; private set; } = "door";
    public double? MaxLengthCm { get; private set; }
    public double? MaxWidthCm { get; private set; }
    public double? MaxHeightCm { get; private set; }
    public double? MaxPieceKg { get; private set; }
    public bool RotationAllowed { get; private set; }
    public string SourceUrl { get; private set; } = "";
    public string SourceNote { get; private set; } = "";
    public DateOnly? ValidFrom { get; private set; }
    public DateOnly? ValidTo { get; private set; }
    public bool Verified { get; private set; }
    public bool Enabled { get; private set; } = true;
    public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.UtcNow;

    public void Update(string airlineCode, string aircraftType, string origin, string destination,
        string flightNumber, string compartment, string limitType, double? maxLengthCm,
        double? maxWidthCm, double? maxHeightCm, double? maxPieceKg, bool rotationAllowed,
        string sourceUrl, string sourceNote, DateOnly? validFrom, DateOnly? validTo, bool verified, bool enabled,
        string aircraftCategory = "unspecified")
    {
        airlineCode = airlineCode.Trim().ToUpperInvariant();
        aircraftType = aircraftType.Trim().ToUpperInvariant();
        origin = origin.Trim().ToUpperInvariant();
        destination = destination.Trim().ToUpperInvariant();
        flightNumber = flightNumber.Trim().ToUpperInvariant();
        compartment = compartment.Trim();
        sourceUrl = sourceUrl.Trim();
        sourceNote = sourceNote.Trim();
        if (airlineCode.Length is not (0 or 2) || airlineCode.Length == 2 && !airlineCode.All(char.IsAsciiLetter)
            || origin.Length is not (0 or 3) || origin.Length == 3 && !origin.All(char.IsAsciiLetter)
            || destination.Length is not (0 or 3) || destination.Length == 3 && !destination.All(char.IsAsciiLetter))
            throw new ArgumentException("航司需填写两字码或留空（留空表示通用机型资料），起运地和目的地需填写三字码或留空。");
        if (aircraftType.Length > 40 || flightNumber.Length > 20 || compartment.Length > 80
            || sourceUrl.Length > 1024 || sourceNote.Length > 2000)
            throw new ArgumentException("机型、航班号、舱位或来源说明过长。");
        if (airlineCode.Length == 0 && flightNumber.Length > 0)
            throw new ArgumentException("通用机型资料（航司留空）不能填写航班号。");
        if (flightNumber.Length > 0 && (!flightNumber.StartsWith(airlineCode, StringComparison.Ordinal)
            || flightNumber.Length <= 2 || !flightNumber[2..].All(char.IsAsciiLetterOrDigit)))
            throw new ArgumentException("航班号应以当前航司两字码开头，例如 QR818。");
        if (limitType is not ("door" or "uld" or "loadable" or "plate_load")) throw new ArgumentException("限制类型无效。");
        if (aircraftCategory is not ("unspecified" or "widebody_passenger" or "narrowbody_passenger" or "freighter"))
            throw new ArgumentException("机型类别无效。");
        foreach (var value in new[] { maxLengthCm, maxWidthCm, maxHeightCm, maxPieceKg })
            if (value is { } number && (!double.IsFinite(number) || number <= 0 || number > 100000))
                throw new ArgumentException("尺寸和单件重量必须为正数。");
        if (limitType == "plate_load")
        {
            if (airlineCode.Length == 0 || sourceNote.Length == 0)
                throw new ArgumentException("航司板型限重必须填写航司和来源中的完整限制条件。");
            if (maxLengthCm is not null || maxWidthCm is not null || maxHeightCm is not null || maxPieceKg is not null)
                throw new ArgumentException("板总重不能录入单件重量或货物尺寸字段，请在来源说明保留原始条件。");
        }
        else if (maxLengthCm is null && maxWidthCm is null && maxHeightCm is null && maxPieceKg is null)
            throw new ArgumentException("至少填写一项尺寸或单件重量限制。");
        if (validFrom is not null && validTo is not null && validFrom > validTo)
            throw new ArgumentException("失效日期不能早于生效日期。");
        if (verified && sourceUrl.Length == 0 && sourceNote.Length == 0)
            throw new ArgumentException("已核实规则需要填写来源链接或核实说明。");
        if (sourceUrl.Length > 0 && (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")))
            throw new ArgumentException("来源链接需使用 http 或 https 地址。");
        AirlineCode = airlineCode; AircraftType = aircraftType; AircraftCategory = aircraftCategory;
        Origin = origin; Destination = destination;
        FlightNumber = flightNumber; Compartment = compartment; LimitType = limitType;
        MaxLengthCm = maxLengthCm; MaxWidthCm = maxWidthCm; MaxHeightCm = maxHeightCm; MaxPieceKg = maxPieceKg;
        RotationAllowed = rotationAllowed; SourceUrl = sourceUrl; SourceNote = sourceNote;
        ValidFrom = validFrom; ValidTo = validTo; Verified = verified; Enabled = enabled;
        UpdatedAt = DateTimeOffset.UtcNow;
    }
}
