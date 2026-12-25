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

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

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
    }
}
