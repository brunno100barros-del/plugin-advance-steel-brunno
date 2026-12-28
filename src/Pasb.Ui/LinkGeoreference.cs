using System;
using System.IO;
using Pasb.Georeferencing;

namespace Pasb.Ui;

/// <summary>
/// Georreferência da exportação IFC usada ao contrário: leva um IFC em coordenadas de obra para o lugar certo no desenho.
/// Assim o IFC vinculado e o IFC exportado pelo PASB usam a mesma referência.
/// </summary>
public static class LinkGeoreference
{
    /// <summary>
    /// Matriz IFC → desenho em metros (4×4, translação na última linha), ou nula. A configuração da exportação é uma só por
    /// usuário: só vale se a última exportação foi deste desenho (o arquivo de saída tem o nome dele).
    /// </summary>
    public static double[]? FromExport(ExportSettings s, string drawing, double unitToMeters)
    {
        if (!string.Equals(Path.GetFileNameWithoutExtension(s.OutputPath), Path.GetFileNameWithoutExtension(drawing), StringComparison.OrdinalIgnoreCase)) return null;
        if (s.ToGeoParameters(unitToMeters) is not { } g || Georeference.Validate(g).Count > 0) return null;
        double a = g.RotationDegrees * Math.PI / 180.0, c = Math.Cos(a), n = Math.Sin(a);
        Point3 o = Georeference.ToModel(g, new Point3(0, 0, 0));
        return new[] { c, -n, 0, 0, n, c, 0, 0, 0, 0, 1, 0, o.X * unitToMeters, o.Y * unitToMeters, o.Z * unitToMeters, 1 };
    }
}
