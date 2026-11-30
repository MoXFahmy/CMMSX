namespace FourC.Cmms.Migration;

/// <summary>
/// The most rows one save of the importer should hold (0.29.7): well under SQL Server's lock-escalation point (about 5,000 rows),
/// so an import never locks a whole table while other clients work. <see cref="LegacyImportOptions.BatchSize"/> defaults to it.
/// </summary>
public static class ImportBatch
{
    public const int Size = 2000;
}
