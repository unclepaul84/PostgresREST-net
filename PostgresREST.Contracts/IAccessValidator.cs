using Microsoft.AspNetCore.Http;
using PostgresREST.Models;
using System.Collections.Immutable;

namespace PostgresREST.Contracts
{
    public interface IAccessValidator
    {
        void Check_Access_and_Modify_WHERE_for_GET(IHttpContextAccessor httpContextAccessor, string table, IImmutableDictionary<string, ColumnInfo> columns, List<PostgresREST.Models.ColumnInfo> pkColumns, List<string> filterConditions);
        IEnumerable<dynamic> Filter_Response_for_GET(IHttpContextAccessor httpContextAccessor, string table, IImmutableDictionary<string, ColumnInfo> columns, IEnumerable<dynamic> result);
        void Check_Access_and_Modify_BODY_for_POST(IHttpContextAccessor httpContextAccessor, string table, IImmutableDictionary<string, ColumnInfo> columns , Dictionary<string, object> body);
        void Check_Access_and_Modify_BODY_for_PUT(IHttpContextAccessor httpContextAccessor, string table, IImmutableDictionary<string, ColumnInfo> columns,List<ColumnInfo> pkColumns, string[] idParts, Dictionary<string, object> body);
        void Check_Access_for_DELETE(IHttpContextAccessor httpContextAccessor, string table, IImmutableDictionary<string, ColumnInfo> columns, List<ColumnInfo> pkColumns, string[] idParts, out string additionalFilter);
        void Check_Access_for_StoredProcedure_POST(IHttpContextAccessor httpContextAccessor, string procedureName, Dictionary<string, string> parameterLookup, Dictionary<string, object?> convertedParams);
    }
}
