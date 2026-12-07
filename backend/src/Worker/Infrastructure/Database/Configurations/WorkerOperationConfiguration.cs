using Kaban.Worker.Features.Tasks.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kaban.Worker.Infrastructure.Database.Configurations;

public sealed class WorkerOperationConfiguration : IEntityTypeConfiguration<WorkerOperation>
{
    public void Configure(EntityTypeBuilder<WorkerOperation> builder)
    {
        builder.ToTable("worker_operations");
        builder.HasKey(x => x.OperationId);
        builder.Property(x => x.OperationId).ValueGeneratedOnAdd();
        builder.HasIndex(x => x.RequestId).IsUnique();
        builder.HasIndex(x => x.TaskId);

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(24)
            .HasDefaultValue(WorkerOperationStatus.Processing)
            .IsRequired();
        builder.Property(x => x.Attempts).HasDefaultValue(0).IsRequired();
        builder.Property(x => x.LastUpdated).HasDefaultValueSql("now()").IsRequired();
        builder.Property(x => x.LeaseToken).HasColumnType("uuid");
        builder.Property(x => x.LeaseUntil).HasColumnType("timestamp with time zone");
        builder.Property(x => x.Response).HasColumnType("jsonb");

        builder.HasOne(x => x.Task)
            .WithMany()
            .HasForeignKey(x => x.TaskId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
