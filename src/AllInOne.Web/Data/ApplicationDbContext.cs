using AllInOne.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<WorkTask> WorkTasks => Set<WorkTask>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<TaskActivity> TaskActivities => Set<TaskActivity>();
    public DbSet<TaskAttachment> TaskAttachments => Set<TaskAttachment>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<ChatAttachment> ChatAttachments => Set<ChatAttachment>();
    public DbSet<ChatReaction> ChatReactions => Set<ChatReaction>();
    public DbSet<ChatStar> ChatStars => Set<ChatStar>();
    public DbSet<ChatPin> ChatPins => Set<ChatPin>();
    public DbSet<ChatReadState> ChatReadStates => Set<ChatReadState>();
    public DbSet<ReviewSettings> ReviewSettings => Set<ReviewSettings>();
    public DbSet<ReviewRepository> ReviewRepositories => Set<ReviewRepository>();
    public DbSet<PullRequestRecord> PullRequests => Set<PullRequestRecord>();
    public DbSet<PullRequestReviewAction> PullRequestReviewActions => Set<PullRequestReviewAction>();
    public DbSet<AiPrReviewResult> AiPrReviewResults => Set<AiPrReviewResult>();
    public DbSet<DeveloperGrowthBrief> DeveloperGrowthBriefs => Set<DeveloperGrowthBrief>();
    public DbSet<StagingQaRun> StagingQaRuns => Set<StagingQaRun>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(x => x.Team).HasMaxLength(20);
            entity.Property(x => x.GitHubUsername).HasMaxLength(100);
            entity.Property(x => x.DefaultReviewerUserId).HasMaxLength(450);
        });

        builder.Entity<Project>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(120).IsRequired();
            entity.Property(x => x.Description).HasMaxLength(1000);
            entity.Property(x => x.CreatedById).HasMaxLength(450).IsRequired();
        });

        builder.Entity<WorkTask>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Description).HasMaxLength(4000);
            entity.Property(x => x.Labels).HasMaxLength(200);
            entity.Property(x => x.AssigneeId).HasMaxLength(450);
            entity.Property(x => x.CreatedById).HasMaxLength(450).IsRequired();
            entity.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.ProjectId);
            entity.HasIndex(x => x.AssigneeId);
            entity.HasIndex(x => x.Status);
        });

        builder.Entity<TaskComment>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.AuthorId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Body).HasMaxLength(4000).IsRequired();
            entity.HasOne(x => x.Task).WithMany(x => x.Comments).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TaskActivity>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ActorId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Message).HasMaxLength(500).IsRequired();
            entity.HasOne(x => x.Task).WithMany(x => x.Activities).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TaskAttachment>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            entity.Property(x => x.StoredName).HasMaxLength(80).IsRequired();
            entity.Property(x => x.ContentType).HasMaxLength(200);
            entity.Property(x => x.UploadedById).HasMaxLength(450).IsRequired();
            entity.HasOne(x => x.Task).WithMany(x => x.Attachments).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ChatMessage>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ConversationKey).HasMaxLength(120).IsRequired();
            entity.Property(x => x.SenderId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Body).HasMaxLength(4000).IsRequired();
            entity.HasIndex(x => x.ConversationKey);
            entity.HasOne(x => x.ParentMessage).WithMany().HasForeignKey(x => x.ParentMessageId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(x => new { x.ParentMessageId, x.CreatedAt });
        });

        builder.Entity<ChatReadState>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.ConversationKey).HasMaxLength(120).IsRequired();
            entity.HasIndex(x => new { x.UserId, x.ConversationKey }).IsUnique();
        });

        builder.Entity<ChatAttachment>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            entity.Property(x => x.StoredName).HasMaxLength(80).IsRequired();
            entity.Property(x => x.ContentType).HasMaxLength(200);
            entity.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            entity.HasOne(x => x.Message).WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.MessageId);
        });

        builder.Entity<ChatReaction>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Emoji).HasMaxLength(16).IsRequired();
            entity.HasOne(x => x.Message).WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.MessageId, x.UserId, x.Emoji }).IsUnique();
        });

        builder.Entity<ChatStar>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.ConversationKey).HasMaxLength(120).IsRequired();
            entity.HasIndex(x => new { x.UserId, x.ConversationKey }).IsUnique();
        });

        builder.Entity<ChatPin>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ConversationKey).HasMaxLength(120).IsRequired();
            entity.Property(x => x.PinnedById).HasMaxLength(450).IsRequired();
            entity.HasOne(x => x.Message).WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.MessageId).IsUnique();
            entity.HasIndex(x => x.ConversationKey);
        });

        // ---------- Code review & growth ----------
        // Every FK to AspNetUsers uses NoAction to avoid SQL Server multiple-cascade-path errors.
        builder.Entity<ReviewSettings>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.GitHubToken).HasMaxLength(500);
            entity.Property(x => x.AiProvider).HasMaxLength(20).IsRequired();
            entity.Property(x => x.AiModel).HasMaxLength(100).IsRequired();
            entity.Property(x => x.AiApiKey).HasMaxLength(500);
            entity.Property(x => x.WebhookSecret).HasMaxLength(500);
            entity.Property(x => x.StagingBaseUrl).HasMaxLength(500);
            entity.Property(x => x.StagingLoginPath).HasMaxLength(200).HasDefaultValue("/login");
            entity.Property(x => x.StagingTestEmail).HasMaxLength(256);
            entity.Property(x => x.StagingTestPassword).HasMaxLength(500);
            entity.Property(x => x.StagingShopifyWebhookSecret).HasMaxLength(500);
            entity.Property(x => x.StagingQaAutoOnMerge).HasDefaultValue(true);
            entity.Property(x => x.StagingQaAutoOnApprove).HasDefaultValue(false);
        });

        builder.Entity<ReviewRepository>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Ignore(x => x.FullName);
            entity.Property(x => x.Owner).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Team).HasMaxLength(20).IsRequired();
            entity.Property(x => x.DefaultBranch).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ReviewGuidelines).HasMaxLength(4000);
            entity.HasIndex(x => new { x.Owner, x.Name }).IsUnique();
        });

        builder.Entity<PullRequestRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Title).HasMaxLength(300).IsRequired();
            entity.Property(x => x.Description).HasMaxLength(8000).IsRequired();
            entity.Property(x => x.HtmlUrl).HasMaxLength(500).IsRequired();
            entity.Property(x => x.State).HasMaxLength(20).IsRequired();
            entity.Property(x => x.AuthorGitHubLogin).HasMaxLength(100).IsRequired();
            entity.Property(x => x.AuthorUserId).HasMaxLength(450);
            entity.Property(x => x.AssignedReviewerId).HasMaxLength(450);
            entity.Property(x => x.HeadSha).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ComplexityTag).HasMaxLength(20).IsRequired();
            entity.Property(x => x.ReviewStatus).HasMaxLength(30).IsRequired();
            entity.HasOne(x => x.Repository).WithMany(x => x.PullRequests).HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AuthorUserId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssignedReviewerId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(x => new { x.RepositoryId, x.PrNumber }).IsUnique();
            entity.HasIndex(x => x.ReviewStatus);
            entity.HasIndex(x => x.AuthorUserId);
            entity.HasIndex(x => x.AssignedReviewerId);
        });

        builder.Entity<PullRequestReviewAction>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ReviewerUserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Decision).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Comment).HasMaxLength(4000);
            entity.HasOne(x => x.PullRequest).WithMany(x => x.ReviewActions).HasForeignKey(x => x.PullRequestId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ReviewerUserId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(x => new { x.ReviewerUserId, x.CreatedAtUtc });
        });

        builder.Entity<AiPrReviewResult>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.HeadSha).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Provider).HasMaxLength(120).IsRequired();
            entity.Property(x => x.Model).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Summary).IsRequired();
            entity.Property(x => x.FindingsJson).IsRequired();
            entity.Property(x => x.ComplexityTag).HasMaxLength(20).IsRequired();
            entity.Property(x => x.QuestionsForAuthorJson).IsRequired();
            entity.Property(x => x.TopicsJson).IsRequired();
            entity.HasOne(x => x.PullRequest).WithMany(x => x.AiReviews).HasForeignKey(x => x.PullRequestId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.PullRequestId, x.CreatedAtUtc });
        });

        builder.Entity<StagingQaRun>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.TriggeredBy).HasMaxLength(20).IsRequired();
            entity.Property(x => x.StagingUrl).HasMaxLength(500).IsRequired();
            entity.HasOne(x => x.PullRequest).WithMany().HasForeignKey(x => x.PullRequestRecordId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.PullRequestRecordId, x.CreatedAtUtc });
        });

        builder.Entity<DeveloperGrowthBrief>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.PeriodKey).HasMaxLength(7).IsRequired();
            entity.Property(x => x.PeriodLabel).HasMaxLength(40).IsRequired();
            entity.Property(x => x.StrengthsJson).IsRequired();
            entity.Property(x => x.RecurringPatternsJson).IsRequired();
            entity.Property(x => x.ResolvedFromPrevPeriodJson).IsRequired();
            entity.Property(x => x.CoachingActionsJson).IsRequired();
            entity.Property(x => x.TopicsObservedJson).IsRequired();
            entity.Property(x => x.BreadthSummary).HasMaxLength(200).IsRequired();
            entity.Property(x => x.NextMonthStudyPlanJson).IsRequired();
            entity.Property(x => x.AiNarrative).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(x => new { x.UserId, x.PeriodKey }).IsUnique();
        });
    }
}
