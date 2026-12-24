namespace DalcoBackend.Models;

public class TaskUser
{
    public int Id { get; set; }
    public required int TaskId { get; set; }
    public required int UserId { get; set; }
    public required bool Accepted { get; set; }
}