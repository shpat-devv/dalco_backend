using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Dtos;

/// <summary>?page=1&amp;pageSize=50 on list endpoints, so a list never loads a whole table.</summary>
public class PageQuery
{
    [Range(1, int.MaxValue)] public int Page { get; set; } = 1;
    [Range(1, 100)] public int PageSize { get; set; } = 50;

    // Capped: the product can exceed int, and a wrapped negative offset would return the first page again.
    public int Skip => (int)Math.Min((Page - 1L) * PageSize, int.MaxValue);
}
