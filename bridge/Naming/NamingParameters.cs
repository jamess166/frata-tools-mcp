using Autodesk.Revit.DB;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.Parameters;

namespace FrataToolsMcpBridge.Naming;

/// <summary>A numeric reading of a measurable parameter in a fixed, readable unit.</summary>
public sealed record Measure(double Value, string Unit);

/// <summary>Finds and describes the parameters of naming targets. Works for instance and type parameters, in Revit 2022-2027.</summary>
public static class NamingParameters
{
    /// <summary>
    /// Resolves a parameter by BuiltInParameter name (language independent) or by display name, on the element first and on its type second.
    /// </summary>
    public static Parameter Find(Document doc, Element element, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        if (Enum.TryParse(name, out BuiltInParameter builtIn) && builtIn != BuiltInParameter.INVALID
            && element.get_Parameter(builtIn) is { } byBuiltIn)
            return byBuiltIn;

        return ParameterValueWriter.FindByName(element, name)
            ?? (doc.GetElement(element.GetTypeId()) is { } type ? ParameterValueWriter.FindByName(type, name) : null);
    }

    public static string BuiltInName(Parameter parameter) =>
        parameter.Definition is InternalDefinition d && d.BuiltInParameter != BuiltInParameter.INVALID
            ? d.BuiltInParameter.ToString()
            : null;

    /// <summary>True for lengths, areas, volumes and angles (the kind of value a name can be built from).</summary>
    public static bool IsMeasurement(Parameter parameter) => UnitFor(parameter) is not null;

    /// <summary>The value in mm, m2, m3 or degrees; null when the parameter is not one of those or has no value.</summary>
    public static Measure Read(Parameter parameter)
    {
        var unit = UnitFor(parameter);
        if (unit is null || !parameter.HasValue) return null;

        var (id, label) = unit.Value;
        return new Measure(Math.Round(UnitUtils.ConvertFromInternalUnits(parameter.AsDouble(), id), 3), label);
    }

    /// <summary>The kind of data the parameter holds, as Revit labels it (Length, Area, Text, Yes/No...).</summary>
    public static string DataTypeLabel(Parameter parameter)
    {
        try { return LabelUtils.GetLabelForSpec(parameter.Definition.GetDataType()); }
        catch { return parameter.StorageType.ToString(); }
    }

    public static string Display(Document doc, Parameter parameter) =>
        ElementDataReader.GetParameterDisplayValue(doc, parameter);

    private static (ForgeTypeId Unit, string Label)? UnitFor(Parameter parameter)
    {
        if (parameter.StorageType != StorageType.Double) return null;

        ForgeTypeId spec;
        try { spec = parameter.Definition.GetDataType(); }
        catch { return null; }

        if (spec == SpecTypeId.Length) return (UnitTypeId.Millimeters, "mm");
        if (spec == SpecTypeId.Area)   return (UnitTypeId.SquareMeters, "m2");
        if (spec == SpecTypeId.Volume) return (UnitTypeId.CubicMeters, "m3");
        if (spec == SpecTypeId.Angle)  return (UnitTypeId.Degrees, "deg");
        return null;
    }
}
