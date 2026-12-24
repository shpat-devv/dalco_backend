namespace DalcoBackend.Dtos;

/// <summary>The task's update period ended at DueAt. ReadAt is null until the worker marks it as read.</summary>
public record NotificationResponse(int Id, int TaskId, string TaskName, DateTime DueAt, DateTime? ReadAt);
