using AllInOne.Domain;

namespace AllInOne.Application.Tasks;

public interface ITaskService
{
    Task EnsureSeedAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProjectDto>> GetProjectsAsync(CancellationToken cancellationToken = default);
    Task<ProjectDto> CreateProjectAsync(string name, string description, string actorId, bool canManage, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PersonDto>> GetPeopleAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaskCardDto>> GetBoardAsync(TaskBoardFilter filter, string actorId, CancellationToken cancellationToken = default);
    Task<TaskDetailDto?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken = default);
    Task<Guid> CreateTaskAsync(TaskUpsertModel model, string actorId, bool canManage, CancellationToken cancellationToken = default);
    Task UpdateTaskAsync(Guid taskId, TaskUpsertModel model, string actorId, bool canManage, CancellationToken cancellationToken = default);
    Task MoveTaskAsync(Guid taskId, WorkTaskStatus status, string actorId, bool canManage, CancellationToken cancellationToken = default);
    Task AddCommentAsync(Guid taskId, string body, string actorId, CancellationToken cancellationToken = default);
    Task<TaskAttachmentDto> AddAttachmentAsync(Guid taskId, string fileName, string contentType, Stream content, string actorId, CancellationToken cancellationToken = default);
    Task<(TaskAttachmentDto Meta, string StoredPath)?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default);
    Task<int> CountOpenAssignedAsync(string userId, CancellationToken cancellationToken = default);
    Task<int> CountOverdueAsync(CancellationToken cancellationToken = default);
}
