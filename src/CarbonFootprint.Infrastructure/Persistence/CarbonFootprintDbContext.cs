using CarbonFootprint.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Persistence;

public sealed class CarbonFootprintDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    private readonly IOrganizationScope _organizationScope;

    public CarbonFootprintDbContext(
        DbContextOptions<CarbonFootprintDbContext> options,
        IOrganizationScope organizationScope)
        : base(options)
    {
        _organizationScope = organizationScope;
    }

    public DbSet<OrganizationRecord> Organizations => Set<OrganizationRecord>();
    public DbSet<OrganizationMailSettingsRecord> OrganizationMailSettings => Set<OrganizationMailSettingsRecord>();
    public DbSet<OrganizationMembershipRecord> OrganizationMemberships => Set<OrganizationMembershipRecord>();
    public DbSet<OrganizationInvitationRecord> OrganizationInvitations => Set<OrganizationInvitationRecord>();
    public DbSet<FacilityRecord> Facilities => Set<FacilityRecord>();
    public DbSet<ProductRecord> Products => Set<ProductRecord>();
    public DbSet<ProductVersionRecord> ProductVersions => Set<ProductVersionRecord>();
    public DbSet<InventoryProjectVersionRecord> InventoryProjectVersions => Set<InventoryProjectVersionRecord>();
    public DbSet<PcrVersionRecord> PcrVersions => Set<PcrVersionRecord>();
    public DbSet<PcrStageRuleRecord> PcrStageRules => Set<PcrStageRuleRecord>();
    public DbSet<LifecycleStageDeclarationRecord> LifecycleStageDeclarations => Set<LifecycleStageDeclarationRecord>();
    public DbSet<UnitRecord> Units => Set<UnitRecord>();
    public DbSet<EmissionFactorVersionRecord> EmissionFactorVersions => Set<EmissionFactorVersionRecord>();
    public DbSet<OrganizationFactorSettingRecord> OrganizationFactorSettings => Set<OrganizationFactorSettingRecord>();
    public DbSet<ActivityDataRecord> ActivityData => Set<ActivityDataRecord>();
    public DbSet<InventoryReviewCycleRecord> InventoryReviewCycles => Set<InventoryReviewCycleRecord>();
    public DbSet<InventoryReviewFindingRecord> InventoryReviewFindings => Set<InventoryReviewFindingRecord>();
    public DbSet<InventoryVerificationRecord> InventoryVerifications => Set<InventoryVerificationRecord>();
    public DbSet<InventoryVerificationSampleRecord> InventoryVerificationSamples => Set<InventoryVerificationSampleRecord>();
    public DbSet<EvidenceDocumentRecord> EvidenceDocuments => Set<EvidenceDocumentRecord>();
    public DbSet<EvidenceDocumentVersionRecord> EvidenceDocumentVersions => Set<EvidenceDocumentVersionRecord>();
    public DbSet<EvidenceLinkRecord> EvidenceLinks => Set<EvidenceLinkRecord>();
    public DbSet<CalculationRunRecord> CalculationRuns => Set<CalculationRunRecord>();
    public DbSet<CalculationLineRecord> CalculationLineItems => Set<CalculationLineRecord>();
    public DbSet<CalculationStageSummaryRecord> CalculationStageSummaries => Set<CalculationStageSummaryRecord>();
    public DbSet<CalculationWarningRecord> CalculationWarnings => Set<CalculationWarningRecord>();
    public DbSet<AuditEventRecord> AuditEvents => Set<AuditEventRecord>();
    public DbSet<AdministratorBootstrapRecord> AdministratorBootstrap => Set<AdministratorBootstrapRecord>();
    public DbSet<SystemAuditEventRecord> SystemAuditEvents => Set<SystemAuditEventRecord>();
    public DbSet<AllocationPoolRecord> AllocationPools => Set<AllocationPoolRecord>();
    public DbSet<AllocationPoolShareRecord> AllocationPoolShares => Set<AllocationPoolShareRecord>();
    public DbSet<EvidenceDispositionRecord> EvidenceDispositions => Set<EvidenceDispositionRecord>();
    public DbSet<ManagedFormulaRecord> ManagedFormulas => Set<ManagedFormulaRecord>();
    public DbSet<TransportRouteTemplateRecord> TransportRouteTemplates => Set<TransportRouteTemplateRecord>();
    public DbSet<ActivityImportBatchRecord> ActivityImportBatches => Set<ActivityImportBatchRecord>();
    public DbSet<LegacyImportBatchRecord> LegacyImportBatches => Set<LegacyImportBatchRecord>();
    public DbSet<LegacyStagingRowRecord> LegacyStagingRows => Set<LegacyStagingRowRecord>();
    public DbSet<LegacyImportConflictRecord> LegacyImportConflicts => Set<LegacyImportConflictRecord>();

    private static void ConfigureRowVersions(ModelBuilder builder)
    {
        // Mutable drafts/workflow rows use PostgreSQL xmin; immutable versions never update, so they carry no token.
        foreach (var type in new[]
                 {
                     typeof(OrganizationMailSettingsRecord), typeof(OrganizationMembershipRecord),
                     typeof(OrganizationInvitationRecord), typeof(InventoryProjectVersionRecord),
                     typeof(PcrVersionRecord), typeof(LifecycleStageDeclarationRecord),
                     typeof(EmissionFactorVersionRecord),
                     typeof(InventoryReviewFindingRecord), typeof(InventoryVerificationRecord), typeof(AllocationPoolRecord), typeof(EvidenceDispositionRecord), typeof(ManagedFormulaRecord),
                     typeof(OrganizationFactorSettingRecord)
                 })
        {
            builder.Entity(type).Property(nameof(InventoryProjectVersionRecord.RowVersion))
                .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        }
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("app");
        ConfigureIdentity(builder);
        ConfigureRowVersions(builder);
        ConfigureOrganizations(builder);
        ConfigureProducts(builder);
        ConfigureInventories(builder);
        ConfigureUnitsAndFactors(builder);
        ConfigureCalculations(builder);
        ConfigureAudit(builder);
        ConfigureIdentityGovernance(builder);
        ConfigureLegacyStaging(builder);
        ConfigureTenantFilters(builder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private static void ConfigureIdentity(ModelBuilder builder)
    {
        builder.Entity<ApplicationUser>().ToTable("users", "identity");
        builder.Entity<IdentityRole<Guid>>().ToTable("roles", "identity");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("user_roles", "identity");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims", "identity");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins", "identity");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims", "identity");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens", "identity");
        builder.Entity<IdentityUserLogin<Guid>>().Property(item => item.LoginProvider).HasMaxLength(128);
        builder.Entity<IdentityUserLogin<Guid>>().Property(item => item.ProviderKey).HasMaxLength(128);
        builder.Entity<IdentityUserToken<Guid>>().Property(item => item.LoginProvider).HasMaxLength(128);
        builder.Entity<IdentityUserToken<Guid>>().Property(item => item.Name).HasMaxLength(128);
    }

    private static void ConfigureOrganizations(ModelBuilder builder)
    {
        builder.Entity<OrganizationRecord>(entity =>
        {
            entity.ToTable("organizations");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.EvidenceRetentionYears).IsConcurrencyToken();
            entity.Property(item => item.Name).HasMaxLength(200);
        });
        builder.Entity<OrganizationMailSettingsRecord>(entity =>
        {
            entity.ToTable("organization_mail_settings");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Host).HasMaxLength(300);
            entity.Property(item => item.Username).HasMaxLength(320);
            entity.Property(item => item.EncryptedPassword).HasMaxLength(4000);
            entity.Property(item => item.FromAddress).HasMaxLength(320);
            entity.Property(item => item.FromName).HasMaxLength(200);
            entity.HasIndex(item => item.OrganizationId).IsUnique();
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<OrganizationMembershipRecord>(entity =>
        {
            entity.ToTable("organization_memberships");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Role).HasMaxLength(50);
            entity.HasIndex(item => new { item.OrganizationId, item.UserId }).IsUnique();
            entity.HasIndex(item => item.UserId)
                .IsUnique()
                .HasFilter("revoked_at IS NULL")
                .HasDatabaseName("ux_organization_memberships_active_user");
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<OrganizationInvitationRecord>(entity =>
        {
            entity.ToTable("organization_invitations");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Email).HasMaxLength(320);
            entity.Property(item => item.Role).HasMaxLength(50);
            entity.Property(item => item.TokenSha256).HasMaxLength(64);
            entity.HasIndex(item => item.TokenSha256).IsUnique();
            entity.HasIndex(item => new { item.OrganizationId, item.Email });
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.InvitedBy).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<FacilityRecord>(entity =>
        {
            entity.ToTable("facilities");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Code).HasMaxLength(100);
            entity.Property(item => item.Name).HasMaxLength(300);
            entity.HasIndex(item => new { item.OrganizationId, item.Code }).IsUnique();
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureProducts(ModelBuilder builder)
    {
        builder.Entity<ProductRecord>(entity =>
        {
            entity.ToTable("products");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).HasMaxLength(300);
            entity.Property(item => item.CategoryCode).HasMaxLength(100);
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FacilityRecord>().WithMany().HasForeignKey(item => item.FacilityId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ProductVersionRecord>(entity =>
        {
            entity.ToTable("product_versions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.NameZhTw).HasMaxLength(300);
            entity.HasIndex(item => new { item.ProductId, item.VersionNumber }).IsUnique();
            entity.HasOne<ProductRecord>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureInventories(ModelBuilder builder)
    {
        builder.Entity<InventoryProjectVersionRecord>(entity =>
        {
            entity.ToTable("inventory_project_versions");
            entity.Property(item => item.RevocationReason).HasMaxLength(2000);
            entity.HasKey(item => item.Id);
            entity.Property(item => item.FunctionalUnit).HasMaxLength(200);
            entity.Property(item => item.DeclaredUnit).HasMaxLength(200);
            entity.Property(item => item.SystemBoundary).HasMaxLength(1000);
            entity.Property(item => item.AllocationMethod).HasMaxLength(200);
            entity.Property(item => item.AllocationReason).HasMaxLength(2000);
            entity.Property(item => item.Exclusions).HasMaxLength(4000);
            entity.Property(item => item.Assumptions).HasMaxLength(4000);
            entity.Property(item => item.EstimationReason).HasMaxLength(4000);
            entity.Property(item => item.PcrVersion).HasMaxLength(200);
            entity.Property(item => item.WorkflowStatus).HasMaxLength(50);
            entity.Property(item => item.ReviewComment).HasMaxLength(2000);
            entity.HasIndex(item => new { item.ProductVersionId, item.VersionNumber }).IsUnique();
            entity.HasIndex(item => new { item.OrganizationId, item.WorkflowStatus });
            entity.HasIndex(item => item.PcrVersionId);
            entity.HasOne<ProductVersionRecord>().WithMany().HasForeignKey(item => item.ProductVersionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PcrVersionRecord>().WithMany().HasForeignKey(item => item.PcrVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PcrVersionRecord>(entity =>
        {
            entity.ToTable("pcr_versions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.RegistrationNumber).HasMaxLength(100);
            entity.Property(item => item.Title).HasMaxLength(300);
            entity.Property(item => item.PublicationStatus).HasMaxLength(30);
            entity.Property(item => item.SourceReference).HasMaxLength(500);
            entity.Property(item => item.StandardCode).HasMaxLength(100);
            entity.Property(item => item.CccClassification).HasMaxLength(100);
            entity.Property(item => item.Applicability).HasMaxLength(2000);
            entity.Property(item => item.RuleRequirements).HasMaxLength(4000);
            entity.Property(item => item.OriginalDocumentName).HasMaxLength(300);
            entity.Property(item => item.OriginalDocumentObjectKey).HasMaxLength(1000);
            entity.Property(item => item.OriginalDocumentContentType).HasMaxLength(200);
            entity.Property(item => item.OriginalDocumentSha256).HasMaxLength(64);
            entity.Property(item => item.OriginalDocumentScanStatus).HasMaxLength(30);
            entity.Property(item => item.ProductCategoryPatterns).HasMaxLength(1000);
            entity.Property(item => item.FunctionalUnitPattern).HasMaxLength(500);
            entity.Property(item => item.DeclaredUnitCode).HasMaxLength(50);
            entity.Property(item => item.SystemBoundaryCode).HasMaxLength(200);
            entity.Property(item => item.PermittedAllocationMethodsCsv).HasMaxLength(1000);
            entity.Property(item => item.CutoffThresholdPercent).HasPrecision(9, 6);
            entity.Property(item => item.FormulaRuleSetVersion).HasMaxLength(200);
            entity.Property(item => item.ReportingRequirements).HasMaxLength(4000);
            entity.Property(item => item.CustomRuleJustification).HasMaxLength(4000);
            entity.Property(item => item.CustomApprovalStatus).HasMaxLength(30);
            entity.Property(item => item.DeprecationReason).HasMaxLength(2000);
            entity.Property(item => item.ReviewStatus).HasMaxLength(30);
            entity.HasIndex(item => new { item.OrganizationId, item.RegistrationNumber, item.VersionNumber }).IsUnique();
            entity.HasIndex(item => new { item.OrganizationId, item.RuleSetId, item.VersionNumber }).IsUnique();
            entity.HasOne<PcrVersionRecord>()
                .WithMany()
                .HasForeignKey(item => item.SupersedesVersionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(item => item.CreatedBy)
                .OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PcrStageRuleRecord>(entity =>
        {
            entity.ToTable("pcr_stage_rules");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Requirement).HasMaxLength(30);
            entity.Property(item => item.PermittedActivityKindsCsv).HasMaxLength(1000);
            entity.Property(item => item.RequiredFieldsCsv).HasMaxLength(1000);
            entity.HasIndex(item => new { item.PcrVersionId, item.LifecycleStage }).IsUnique();
            entity.HasOne<PcrVersionRecord>()
                .WithMany()
                .HasForeignKey(item => item.PcrVersionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ActivityDataRecord>(entity =>
        {
            entity.ToTable("activity_data_versions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.RetiredAt).IsConcurrencyToken();
            entity.Property(item => item.Name).HasMaxLength(300);
            entity.Property(item => item.ActivityKind).HasMaxLength(100);
            entity.Property(item => item.SupplierOrScenario).HasMaxLength(1000);
            entity.Property(item => item.EquipmentCategory).HasMaxLength(200);
            entity.Property(item => item.DataSourceType).HasMaxLength(200);
            entity.Property(item => item.DataProvider).HasMaxLength(300);
            entity.Property(item => item.CollectionMethod).HasMaxLength(300);
            entity.Property(item => item.SourceReference).HasMaxLength(500);
            entity.Property(item => item.RawValue).HasPrecision(30, 12);
            entity.Property(item => item.CanonicalValue).HasPrecision(30, 12);
            entity.Property(item => item.RawUnitCode).HasMaxLength(50);
            entity.Property(item => item.CanonicalUnitCode).HasMaxLength(50);
            entity.Property(item => item.ConversionRuleVersion).HasMaxLength(100);
            entity.Property(item => item.AmountFormulaId).HasMaxLength(150);
            entity.Property(item => item.FormulaInputsJson).HasColumnType("jsonb");
            entity.Property(item => item.EvidenceSha256).HasMaxLength(64);
            entity.Property(item => item.AllocationFactor).HasPrecision(18, 15);
            entity.HasOne<AllocationPoolRecord>().WithMany().HasForeignKey(item => item.AllocationPoolId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(item => item.TransportLegJson).HasColumnType("jsonb");
            entity.HasOne<ManagedFormulaRecord>().WithMany().HasForeignKey(item => item.ManagedFormulaId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(item => item.QualityAssessmentJson).HasColumnType("jsonb");
            entity.Property(item => item.EstimationReason).HasMaxLength(4000);
            entity.Property(item => item.DataQuality).HasMaxLength(100);
            entity.HasOne<InventoryProjectVersionRecord>().WithMany().HasForeignKey(item => item.InventoryProjectVersionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<EmissionFactorVersionRecord>().WithMany().HasForeignKey(item => item.FactorVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<LifecycleStageDeclarationRecord>(entity =>
        {
            entity.ToTable("lifecycle_stage_declarations");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Reason).HasMaxLength(2000);
            entity.HasIndex(item => new { item.InventoryProjectVersionId, item.LifecycleStage }).IsUnique();
            entity.HasOne<InventoryProjectVersionRecord>().WithMany().HasForeignKey(item => item.InventoryProjectVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AllocationPoolRecord>(entity =>
        {
            entity.ToTable("allocation_pools");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).HasMaxLength(200);
            entity.Property(item => item.ProcessDescription).HasMaxLength(1000);
            entity.Property(item => item.Method).HasMaxLength(40);
            entity.Property(item => item.BasisUnitCode).HasMaxLength(40);
            entity.Property(item => item.Currency).HasMaxLength(3);
            entity.Property(item => item.ValuationPeriod).HasMaxLength(100);
            entity.Property(item => item.EvidenceReference).HasMaxLength(500);
            entity.Property(item => item.CalculationBasis).HasMaxLength(2000);
            entity.Property(item => item.TotalBasis).HasPrecision(28, 10);
            entity.Property(item => item.Status).HasMaxLength(20);
            entity.HasIndex(item => new { item.OrganizationId, item.PoolKey, item.VersionNumber }).IsUnique();
            entity.HasOne<FacilityRecord>().WithMany().HasForeignKey(item => item.FacilityId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AllocationPoolShareRecord>(entity =>
        {
            entity.ToTable("allocation_pool_shares");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.BasisValue).HasPrecision(28, 10);
            entity.Property(item => item.Share).HasPrecision(18, 15);
            entity.HasIndex(item => new { item.AllocationPoolId, item.ProductVersionId }).IsUnique();
            entity.HasOne<AllocationPoolRecord>().WithMany().HasForeignKey(item => item.AllocationPoolId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ProductVersionRecord>().WithMany().HasForeignKey(item => item.ProductVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ManagedFormulaRecord>(entity =>
        {
            entity.ToTable("managed_formulas");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).HasMaxLength(200);
            entity.Property(item => item.ActivityKind).HasMaxLength(60);
            entity.Property(item => item.Expression).HasMaxLength(500);
            entity.Property(item => item.InputsJson).HasColumnType("jsonb");
            entity.Property(item => item.OutputUnitCode).HasMaxLength(40);
            entity.Property(item => item.Basis).HasMaxLength(2000);
            entity.Property(item => item.TestCasesJson).HasColumnType("jsonb");
            entity.Property(item => item.Status).HasMaxLength(20);
            entity.Property(item => item.ReviewComment).HasMaxLength(2000);
            entity.Property(item => item.WithdrawalReason).HasMaxLength(2000);
            entity.HasIndex(item => new { item.FormulaKey, item.VersionNumber }).IsUnique();
            entity.HasIndex(item => new { item.OrganizationId, item.Status });
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<TransportRouteTemplateRecord>(entity =>
        {
            entity.ToTable("transport_route_templates");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).HasMaxLength(200);
            entity.Property(item => item.LegsJson).HasColumnType("jsonb");
            entity.HasIndex(item => item.OrganizationId);
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ActivityImportBatchRecord>(entity =>
        {
            entity.ToTable("activity_import_batches");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.TemplateVersion).HasMaxLength(40);
            entity.Property(item => item.SourceFileName).HasMaxLength(260);
            entity.Property(item => item.SourceFileSha256).HasMaxLength(64);
            entity.Property(item => item.Mode).HasMaxLength(20);
            entity.Property(item => item.Status).HasMaxLength(20);
            entity.Property(item => item.ErrorsJson).HasColumnType("jsonb");
            entity.HasIndex(item => new { item.InventoryProjectVersionId, item.SourceFileSha256 });
            entity.HasOne<InventoryProjectVersionRecord>().WithMany().HasForeignKey(item => item.InventoryProjectVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<InventoryReviewCycleRecord>(entity =>
        {
            entity.ToTable("inventory_review_cycles");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ReadinessReportSha256).HasMaxLength(64);
            entity.Property(item => item.InputSha256).HasMaxLength(64);
            entity.Property(item => item.Outcome).HasMaxLength(40);
            entity.Property(item => item.DecisionComment).HasMaxLength(4000);
            entity.HasIndex(item => new { item.InventoryProjectVersionId, item.CycleNumber }).IsUnique();
            entity.HasOne<InventoryProjectVersionRecord>().WithMany().HasForeignKey(item => item.InventoryProjectVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<InventoryReviewFindingRecord>(entity =>
        {
            entity.ToTable("inventory_review_findings");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Phase).HasMaxLength(20);
            entity.Property(item => item.Severity).HasMaxLength(20);
            entity.Property(item => item.Category).HasMaxLength(40);
            entity.Property(item => item.TargetType).HasMaxLength(40);
            entity.Property(item => item.Description).HasMaxLength(4000);
            entity.Property(item => item.Status).HasMaxLength(20);
            entity.Property(item => item.Response).HasMaxLength(4000);
            entity.Property(item => item.Resolution).HasMaxLength(4000);
            entity.HasIndex(item => new { item.InventoryProjectVersionId, item.Status });
            entity.HasIndex(item => new { item.OwnerUserId, item.Status });
            entity.HasOne<InventoryProjectVersionRecord>().WithMany().HasForeignKey(item => item.InventoryProjectVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<InventoryVerificationRecord>(entity =>
        {
            entity.ToTable("inventory_verifications");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.VerificationOrganization).HasMaxLength(300);
            entity.Property(item => item.VerifierQualification).HasMaxLength(500);
            entity.Property(item => item.EngagementReference).HasMaxLength(200);
            entity.Property(item => item.Scope).HasMaxLength(4000);
            entity.Property(item => item.SamplingPlan).HasMaxLength(4000);
            entity.Property(item => item.SamplingRecords).HasMaxLength(8000);
            entity.Property(item => item.ChecklistSummary).HasMaxLength(8000);
            entity.Property(item => item.Conclusion).HasMaxLength(20);
            entity.Property(item => item.ConclusionStatement).HasMaxLength(8000);
            entity.Property(item => item.StatementSha256).HasMaxLength(64);
            entity.HasIndex(item => item.InventoryProjectVersionId);
            entity.HasOne<InventoryProjectVersionRecord>().WithMany().HasForeignKey(item => item.InventoryProjectVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<InventoryVerificationSampleRecord>(entity =>
        {
            entity.ToTable("inventory_verification_samples");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.TargetType).HasMaxLength(40);
            entity.Property(item => item.Reason).HasMaxLength(2000);
            entity.Property(item => item.Procedure).HasMaxLength(4000);
            entity.Property(item => item.Result).HasMaxLength(4000);
            entity.HasIndex(item => item.VerificationId);
            entity.HasOne<InventoryVerificationRecord>().WithMany().HasForeignKey(item => item.VerificationId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<EvidenceDocumentRecord>(entity =>
        {
            entity.ToTable("evidence_documents");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Title).HasMaxLength(300);
            entity.Property(item => item.Category).HasMaxLength(40);
        });
        builder.Entity<EvidenceDocumentVersionRecord>(entity =>
        {
            entity.ToTable("evidence_document_versions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ObjectKey).HasMaxLength(500);
            entity.Property(item => item.OriginalFileName).HasMaxLength(300);
            entity.Property(item => item.ContentType).HasMaxLength(200);
            entity.Property(item => item.Sha256).HasMaxLength(64);
            entity.Property(item => item.ScanStatus).HasMaxLength(30);
            entity.Property(item => item.ScanEngine).HasMaxLength(60);
            entity.Property(item => item.ScanEngineVersion).HasMaxLength(120);
            entity.Property(item => item.StorageStatus).HasMaxLength(30);
            entity.HasIndex(item => new { item.OrganizationId, item.Sha256 });
            entity.HasIndex(item => new { item.DocumentId, item.VersionNumber }).IsUnique();
            entity.HasOne<EvidenceDocumentRecord>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<EvidenceDispositionRecord>(entity =>
        {
            entity.ToTable("evidence_dispositions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Reason).HasMaxLength(1000);
            entity.Property(item => item.Status).HasMaxLength(20);
            entity.HasIndex(item => new { item.OrganizationId, item.Status });
            entity.HasIndex(item => item.DocumentVersionId).IsUnique().HasFilter("status <> 'Rejected'");
            entity.HasOne<EvidenceDocumentVersionRecord>().WithMany().HasForeignKey(item => item.DocumentVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<EvidenceLinkRecord>(entity =>
        {
            entity.ToTable("evidence_links");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.TargetType).HasMaxLength(40);
            entity.HasIndex(item => new { item.TargetType, item.TargetId });
            entity.HasIndex(item => new { item.DocumentVersionId, item.TargetType, item.TargetId }).IsUnique().HasFilter("removed_at IS NULL");
            entity.HasOne<EvidenceDocumentVersionRecord>().WithMany().HasForeignKey(item => item.DocumentVersionId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureUnitsAndFactors(ModelBuilder builder)
    {
        builder.Entity<UnitRecord>(entity =>
        {
            entity.ToTable("units");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ScaleToCanonical).HasPrecision(30, 15);
            entity.Property(item => item.OffsetToCanonical).HasPrecision(30, 15);
            entity.Property(item => item.AliasesCsv).HasMaxLength(500);
            entity.Property(item => item.CompositeExpression).HasMaxLength(200);
            entity.HasIndex(item => new { item.Code, item.CatalogueVersion }).IsUnique();
            entity.HasData(
                new UnitRecord { Id = Guid.Parse("71000000-0000-0000-0000-000000000001"), Code = "kg", Symbol = "kg", Dimension = "mass", ScaleToCanonical = 1m, OffsetToCanonical = 0m, CanonicalCode = "kg", CatalogueVersion = "units-p0-v1", AliasesCsv = "kilogram,kilograms" },
                new UnitRecord { Id = Guid.Parse("71000000-0000-0000-0000-000000000002"), Code = "g", Symbol = "g", Dimension = "mass", ScaleToCanonical = 0.001m, OffsetToCanonical = 0m, CanonicalCode = "kg", CatalogueVersion = "units-p0-v1", AliasesCsv = "gram,grams" },
                new UnitRecord { Id = Guid.Parse("71000000-0000-0000-0000-000000000003"), Code = "kWh", Symbol = "kWh", Dimension = "energy", ScaleToCanonical = 1m, OffsetToCanonical = 0m, CanonicalCode = "kWh", CatalogueVersion = "units-p0-v1", AliasesCsv = "kilowatt-hour" },
                new UnitRecord { Id = Guid.Parse("71000000-0000-0000-0000-000000000004"), Code = "tonne-km", Symbol = "t·km", Dimension = "transport-work", ScaleToCanonical = 1m, OffsetToCanonical = 0m, CanonicalCode = "tonne-km", CatalogueVersion = "units-p0-v1", AliasesCsv = "t-km,tkm", CompositeExpression = "tonne*km" },
                new UnitRecord { Id = Guid.Parse("72000000-0000-0000-0000-000000000001"), Code = "kg", Symbol = "kg", Dimension = "mass", ScaleToCanonical = 1m, OffsetToCanonical = 0m, CanonicalCode = "kg", CatalogueVersion = "units-p0-v2", AliasesCsv = "kilogram,kilograms" },
                new UnitRecord { Id = Guid.Parse("72000000-0000-0000-0000-000000000002"), Code = "g", Symbol = "g", Dimension = "mass", ScaleToCanonical = 0.001m, OffsetToCanonical = 0m, CanonicalCode = "kg", CatalogueVersion = "units-p0-v2", AliasesCsv = "gram,grams" },
                new UnitRecord { Id = Guid.Parse("72000000-0000-0000-0000-000000000003"), Code = "tonne", Symbol = "t", Dimension = "mass", ScaleToCanonical = 1000m, OffsetToCanonical = 0m, CanonicalCode = "kg", CatalogueVersion = "units-p0-v2", AliasesCsv = "ton,tons,tonnes" },
                new UnitRecord { Id = Guid.Parse("72000000-0000-0000-0000-000000000004"), Code = "kWh", Symbol = "kWh", Dimension = "energy", ScaleToCanonical = 1m, OffsetToCanonical = 0m, CanonicalCode = "kWh", CatalogueVersion = "units-p0-v2", AliasesCsv = "kilowatt-hour" },
                new UnitRecord { Id = Guid.Parse("72000000-0000-0000-0000-000000000005"), Code = "tonne-km", Symbol = "t·km", Dimension = "transport-work", ScaleToCanonical = 1m, OffsetToCanonical = 0m, CanonicalCode = "tonne-km", CatalogueVersion = "units-p0-v2", AliasesCsv = "t-km,tkm", CompositeExpression = "tonne*km" },
                new UnitRecord { Id = Guid.Parse("72000000-0000-0000-0000-000000000006"), Code = "piece", Symbol = "pc", Dimension = "count", ScaleToCanonical = 1m, OffsetToCanonical = 0m, CanonicalCode = "piece", CatalogueVersion = "units-p0-v2", AliasesCsv = "pieces,item,items,件,個" });
        });
        builder.Entity<EmissionFactorVersionRecord>(entity =>
        {
            entity.ToTable("emission_factor_versions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Value).HasPrecision(30, 15);
            entity.Property(item => item.Name).HasMaxLength(500);
            entity.Property(item => item.NumeratorUnitCode).HasMaxLength(50);
            entity.Property(item => item.DenominatorUnitCode).HasMaxLength(50);
            entity.Property(item => item.PublicationStatus).HasMaxLength(30);
            entity.Property(item => item.SourceType).HasMaxLength(50);
            entity.Property(item => item.SourceName).HasMaxLength(300);
            entity.Property(item => item.SourceReference).HasMaxLength(500);
            entity.Property(item => item.DatasetName).HasMaxLength(300);
            entity.Property(item => item.OriginalDocumentName).HasMaxLength(300);
            entity.Property(item => item.OriginalDocumentSha256).HasMaxLength(64);
            entity.Property(item => item.Applicability).HasMaxLength(2000);
            entity.Property(item => item.ReviewStatus).HasMaxLength(30);
            entity.HasIndex(item => new { item.FactorId, item.VersionNumber }).IsUnique();
            entity.Property(item => item.SourceRecordKey).HasMaxLength(500);
            // One published global version per source record; concurrent synchronizations cannot duplicate it.
            entity.HasIndex(item => new { item.SourceReference, item.SourceRecordKey }).IsUnique()
                .HasFilter("organization_id IS NULL AND publication_status = 'Published' AND source_record_key <> ''");
            entity.HasOne<EmissionFactorVersionRecord>().WithMany().HasForeignKey(item => item.SupersedesVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<OrganizationFactorSettingRecord>(entity =>
        {
            entity.ToTable("organization_factor_settings");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Alias).HasMaxLength(500);
            entity.Property(item => item.AllowedActivityKinds).HasMaxLength(500);
            entity.HasIndex(item => new { item.OrganizationId, item.FactorId }).IsUnique();
            entity.HasOne<OrganizationRecord>().WithMany().HasForeignKey(item => item.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureCalculations(ModelBuilder builder)
    {
        builder.Entity<CalculationRunRecord>(entity =>
        {
            entity.ToTable("calculation_runs");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.CanonicalInputManifest).HasColumnType("text");
            entity.Property(item => item.DataQualitySummaryJson).HasColumnType("jsonb");
            entity.Property(item => item.InputSha256).HasMaxLength(64);
            entity.Property(item => item.ProductTotal).HasPrecision(38, 15);
            entity.HasIndex(item => new { item.OrganizationId, item.InputSha256 });
            entity.HasOne<InventoryProjectVersionRecord>().WithMany().HasForeignKey(item => item.ProjectVersionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CalculationRunRecord>().WithMany().HasForeignKey(item => item.SupersedesRunId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<CalculationLineRecord>(entity =>
        {
            entity.ToTable("calculation_line_items");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.CanonicalActivityValue).HasPrecision(30, 12);
            entity.Property(item => item.FactorValue).HasPrecision(30, 15);
            entity.Property(item => item.AllocationFactor).HasPrecision(18, 15);
            entity.Property(item => item.Emissions).HasPrecision(38, 15);
            entity.Property(item => item.ActivityAmountFormulaId).HasMaxLength(150);
            entity.Property(item => item.FormulaInputsJson).HasColumnType("jsonb");
            entity.HasOne<CalculationRunRecord>().WithMany().HasForeignKey(item => item.CalculationRunId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<CalculationStageSummaryRecord>(entity =>
        {
            entity.ToTable("calculation_stage_summaries");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Emissions).HasPrecision(38, 15);
            entity.HasIndex(item => new { item.CalculationRunId, item.LifecycleStage }).IsUnique();
            entity.HasOne<CalculationRunRecord>().WithMany().HasForeignKey(item => item.CalculationRunId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<CalculationWarningRecord>(entity =>
        {
            entity.ToTable("calculation_warnings");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Code).HasMaxLength(100);
            entity.Property(item => item.Message).HasMaxLength(1000);
            entity.HasOne<CalculationRunRecord>().WithMany().HasForeignKey(item => item.CalculationRunId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureAudit(ModelBuilder builder)
    {
        builder.Entity<AuditEventRecord>(entity =>
        {
            entity.ToTable("audit_events");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.MetadataJson).HasColumnType("jsonb");
            entity.Property(item => item.CorrelationId).HasMaxLength(100);
            entity.HasIndex(item => new { item.OrganizationId, item.Timestamp });
            entity.HasIndex(item => new { item.OrganizationId, item.ResourceId });
            entity.HasIndex(item => new { item.OrganizationId, item.CorrelationId });
        });
    }

    private static void ConfigureIdentityGovernance(ModelBuilder builder)
    {
        builder.Entity<AdministratorBootstrapRecord>(entity =>
        {
            entity.ToTable("administrator_bootstrap", "identity");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).ValueGeneratedNever();
            entity.Property(item => item.Source).HasMaxLength(100);
            entity.Property(item => item.CorrelationId).HasMaxLength(100);
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_administrator_bootstrap_singleton",
                "id = 1"));
        });
        builder.Entity<SystemAuditEventRecord>(entity =>
        {
            entity.ToTable("system_audit_events", "identity");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Action).HasMaxLength(150);
            entity.Property(item => item.ResourceType).HasMaxLength(100);
            entity.Property(item => item.Source).HasMaxLength(100);
            entity.Property(item => item.CorrelationId).HasMaxLength(100);
            entity.Property(item => item.MetadataJson).HasColumnType("jsonb");
            entity.HasIndex(item => item.Timestamp);
        });
    }

    private static void ConfigureLegacyStaging(ModelBuilder builder)
    {
        builder.Entity<LegacyImportBatchRecord>(entity =>
        {
            entity.ToTable("import_batches", "staging");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.SourceFileName).HasMaxLength(300);
            entity.Property(item => item.SourceFileSha256).HasMaxLength(64);
            entity.Property(item => item.EntityType).HasMaxLength(100);
            entity.Property(item => item.Status).HasMaxLength(30);
            entity.HasIndex(item => new { item.OrganizationId, item.SourceFileSha256, item.EntityType }).IsUnique();
        });
        builder.Entity<LegacyStagingRowRecord>(entity =>
        {
            entity.ToTable("rows", "staging");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.RawSha256).HasMaxLength(64);
            entity.Property(item => item.ParseStatus).HasMaxLength(30);
            entity.HasIndex(item => new { item.ImportBatchId, item.SourceRowNumber }).IsUnique();
            entity.HasOne<LegacyImportBatchRecord>().WithMany().HasForeignKey(item => item.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<LegacyImportConflictRecord>(entity =>
        {
            entity.ToTable("conflicts", "staging");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ConflictKey).HasMaxLength(500);
            entity.HasIndex(item => new { item.ImportBatchId, item.ConflictKey });
            entity.HasOne<LegacyImportBatchRecord>().WithMany().HasForeignKey(item => item.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<LegacyStagingRowRecord>().WithMany().HasForeignKey(item => item.StagingRowId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private void ConfigureTenantFilters(ModelBuilder builder)
    {
        builder.Entity<OrganizationRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.Id == _organizationScope.OrganizationId);
        builder.Entity<OrganizationMailSettingsRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<OrganizationMembershipRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<OrganizationInvitationRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<FacilityRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<ProductRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<ProductVersionRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<InventoryProjectVersionRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<PcrVersionRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<PcrStageRuleRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<LifecycleStageDeclarationRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<EmissionFactorVersionRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null
            && (item.OrganizationId == null || item.OrganizationId == _organizationScope.OrganizationId));
        builder.Entity<OrganizationFactorSettingRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<ActivityDataRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<EvidenceDocumentRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<EvidenceDocumentVersionRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<EvidenceLinkRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<InventoryReviewCycleRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<InventoryReviewFindingRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<InventoryVerificationRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<InventoryVerificationSampleRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<AllocationPoolRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<AllocationPoolShareRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<EvidenceDispositionRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<ManagedFormulaRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<TransportRouteTemplateRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<ActivityImportBatchRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<CalculationRunRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<CalculationLineRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<CalculationStageSummaryRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<CalculationWarningRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<AuditEventRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<LegacyImportBatchRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<LegacyStagingRowRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
        builder.Entity<LegacyImportConflictRecord>().HasQueryFilter(item => _organizationScope.OrganizationId != null && item.OrganizationId == _organizationScope.OrganizationId);
    }

    private void ValidateChanges()
    {
        var immutableTypes = new[]
        {
            typeof(CalculationRunRecord), typeof(CalculationLineRecord),
            typeof(CalculationStageSummaryRecord), typeof(CalculationWarningRecord), typeof(AuditEventRecord),
            typeof(AdministratorBootstrapRecord), typeof(SystemAuditEventRecord),
            typeof(LegacyImportBatchRecord), typeof(LegacyStagingRowRecord), typeof(LegacyImportConflictRecord)
        };
        var immutableChange = ChangeTracker.Entries().FirstOrDefault(entry =>
            immutableTypes.Contains(entry.Metadata.ClrType)
            && entry.State is EntityState.Modified or EntityState.Deleted);
        if (immutableChange is not null)
        {
            throw new InvalidOperationException($"{immutableChange.Metadata.ClrType.Name} 是不可變 append-only 資料。");
        }

        var publishedPcrChange = ChangeTracker.Entries<PcrVersionRecord>()
            .FirstOrDefault(entry =>
                entry.State == EntityState.Modified
                && !string.Equals(
                    entry.Property(item => item.PublicationStatus).OriginalValue,
                    "Draft",
                    StringComparison.Ordinal)
                && entry.Properties.Any(property =>
                    property.IsModified
                    && property.Metadata.Name is not nameof(PcrVersionRecord.PublicationStatus)
                        and not nameof(PcrVersionRecord.WithdrawnAt)
                        and not nameof(PcrVersionRecord.DeprecatedAt)
                        and not nameof(PcrVersionRecord.DeprecationReason)));
        if (publishedPcrChange is not null)
        {
            throw new InvalidOperationException("已發布或撤回的 PCR 規則版本不可修改；請建立新版本。");
        }

        var changedStageRules = ChangeTracker.Entries<PcrStageRuleRecord>()
            .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            .ToArray();
        if (changedStageRules.Length > 0)
        {
            var changedPcrIds = changedStageRules
                .Select(entry => entry.Entity.PcrVersionId)
                .Distinct()
                .ToArray();
            var hasPublishedStageRuleChange = PcrVersions
                .AsNoTracking()
                .Any(item => changedPcrIds.Contains(item.Id)
                    && item.PublicationStatus != "Draft");
            if (hasPublishedStageRuleChange)
            {
                throw new InvalidOperationException("已發布或撤回的 PCR 階段規則不可修改；請建立新版本。");
            }
        }

        // Global factor versions are written only by the unscoped system catalogue; organizations write only their own.
        foreach (var entry in ChangeTracker.Entries<EmissionFactorVersionRecord>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            if (entry.Entity.OrganizationId != _organizationScope.OrganizationId
                || entry.State == EntityState.Modified && !Equals(entry.Property(item => item.OrganizationId).OriginalValue, entry.Entity.OrganizationId))
            {
                throw new InvalidOperationException("資料寫入不符合目前組織範圍。");
            }
        }

        foreach (var entry in ChangeTracker.Entries<IOrganizationOwned>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            if (!_organizationScope.OrganizationId.HasValue || entry.Entity.OrganizationId != _organizationScope.OrganizationId.Value)
            {
                throw new InvalidOperationException("資料寫入不符合目前組織範圍。");
            }
        }
    }
}
