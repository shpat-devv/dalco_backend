using System.ComponentModel.DataAnnotations;
using DalcoBackend.Models;

namespace DalcoBackend.Dtos;

public class ReportDto
{
    [Required] [MaxLength(300)] public required string Message { get; set; }
    [Required] [MaxLength(300)] public required string Difficulties { get; set; }
    [Range(1, int.MaxValue)] public required int TaskId { get; set; }
}

public record ReportResponse(int Id, string Message, string Difficulties, int TaskId, int ProjectId, int AuthorId, DateTime? CreatedAt)
{
    public static ReportResponse From(Report r) =>
        new(r.Id, r.Message, r.Difficulties, r.TaskId, r.ProjectId, r.UserId, r.CreatedAt);
}
