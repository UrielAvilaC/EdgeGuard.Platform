using Dicom.Edge.Hub.Domain.Aggregates.Studies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dicom.Edge.Hub.Persistence.Configurations;

/// <summary>Entregas por destino PACS de un estudio (ADR-003).</summary>
public class StudyPacsDeliveryConfiguration : IEntityTypeConfiguration<StudyPacsDelivery>
{
    public void Configure(EntityTypeBuilder<StudyPacsDelivery> builder)
    {
        builder.ToTable("study_pacs_deliveries");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasMaxLength(50);
        builder.Property(d => d.StudyId).IsRequired().HasMaxLength(50);

        // Sin FK a pacs_servers: el PACS puede borrarse y la entrega debe seguir diciendo a
        // dónde fue. Por eso también se copia el AE.
        builder.Property(d => d.PacsId).HasMaxLength(50);
        builder.Property(d => d.PacsAeTitle).HasMaxLength(16);
        builder.Property(d => d.NodeId).HasMaxLength(50);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(d => d.LastError).HasMaxLength(2048);

        // Un destino aparece una sola vez por estudio. Las entregas sin id (nodo viejo con
        // un AE que el Hub no conoce) quedan fuera del índice: las desduplica el agregado por AE.
        builder.HasIndex(d => new { d.StudyId, d.PacsId })
               .IsUnique()
               .HasFilter("pacs_id IS NOT NULL")
               .HasDatabaseName("ux_study_pacs_deliveries_study_pacs");
    }
}
