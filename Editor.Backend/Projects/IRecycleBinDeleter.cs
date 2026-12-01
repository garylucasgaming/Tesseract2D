namespace Editor.Backend.Projects;

public interface IRecycleBinDeleter
{
    void DeleteFile(string path);

    void DeleteDirectory(string path);
}
