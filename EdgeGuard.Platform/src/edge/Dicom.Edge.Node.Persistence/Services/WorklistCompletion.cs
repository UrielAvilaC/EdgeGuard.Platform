namespace Dicom.Edge.Node.Persistence.Services;

/// <summary>
/// Cierra en la worklist local las órdenes cuyo estudio ya se completó, para que la
/// modalidad deje de verlas en el C-FIND de MWL.
/// </summary>
/// <remarks>
/// Por qué al completarse el estudio y no en el C-FIND: la modalidad vuelve a consultar
/// la worklist varias veces por turno (ver MWL-FIX-1 en <c>WorklistCFindHandler</c>), así
/// que retirar la orden al consultarla la hacía desaparecer antes de adquirir. Completado es
/// el primer momento en que el nodo sabe que la orden ya se ejecutó.
/// <para>
/// Por qué solo prepara los cambios en el contexto recibido: el que llama guarda el estado
/// del estudio y el de la worklist en el mismo <c>SaveChanges</c>. Si se guardaran por
/// separado, una caída entre ambos dejaría el estudio completado y la orden aún visible.
/// </para>
/// </remarks>
internal static class WorklistCompletion
{
    internal const string StatusColumn = "status";
    internal const string Pending = "pending";
    internal const string Completed = "completed";

    /// <summary>
    /// Marca como <see cref="Completed"/> las órdenes <see cref="Pending"/> cuyo número de
    /// acceso coincide con alguno de <paramref name="accessionNumbers"/>. No guarda.
    /// </summary>
    /// <returns>Cuántas órdenes quedaron marcadas.</returns>
    internal static async Task<int> StageCloseAsync(
        EdgeNodeDbContext ctx,
        IEnumerable<string?> accessionNumbers,
        DateTime now,
        CancellationToken ct)
    {
        // El número de acceso llega del objeto DICOM (VR SH), que puede venir con relleno
        // de espacios; la worklist lo guarda tal como lo mandó el HIS, sin relleno.
        var accessions = accessionNumbers
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a!.Trim())
            .ToHashSet(StringComparer.Ordinal);

        // Un estudio sin orden (paciente sin cita) no tiene nada que cerrar.
        if (accessions.Count == 0)
            return 0;

        var items = await ctx.WorklistItems
            .Where(w => accessions.Contains(w.AccessionNumber)
                     && EF.Property<string>(w, StatusColumn) == Pending)
            .ToListAsync(ct);

        foreach (var item in items)
        {
            var entry = ctx.Entry(item);
            entry.Property(StatusColumn).CurrentValue = Completed;
            entry.Property("updated_at").CurrentValue = now;
        }

        return items.Count;
    }
}
