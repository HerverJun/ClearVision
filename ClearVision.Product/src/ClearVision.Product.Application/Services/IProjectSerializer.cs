// IProjectSerializer.cs
// ProjectSerializer接口定义

using ClearVision.Product.Application.DTOs;

namespace ClearVision.Product.Application.Services;

public interface IProjectSerializer
{
    Task<byte[]> SerializeAsync(ProjectDto project);
    Task<ProjectDto?> DeserializeAsync(byte[] data);
}
