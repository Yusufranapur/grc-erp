namespace GRC.Application.Common;

/// <summary>Lightweight operation result used by the service layer (no exception-as-flow-control).</summary>
public class Result
{
    public bool Succeeded { get; protected set; }
    public string? Error { get; protected set; }
    public string? Code { get; protected set; }

    public static Result Success() => new() { Succeeded = true };
    public static Result Fail(string error, string? code = null) => new() { Succeeded = false, Error = error, Code = code };
}

public class Result<T> : Result
{
    public T? Value { get; private set; }

    public static Result<T> Success(T value) => new() { Succeeded = true, Value = value };
    public static new Result<T> Fail(string error, string? code = null) => new() { Succeeded = false, Error = error, Code = code };
}

/// <summary>Standard paged envelope returned by list endpoints.</summary>
public class PagedList<T>
{
    public IReadOnlyList<T> Data { get; set; } = Array.Empty<T>();
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int Total { get; set; }
}
