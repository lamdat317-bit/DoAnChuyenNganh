using System;
using System.Collections.Generic;

namespace DACN.Models.ViewModels
{
    /// <summary>Điều kiện tìm cụm sân (trang Tìm sân, Sân yêu thích).</summary>
    public sealed class FacilitySearchQuery
    {
        public int? SportTypeId { get; init; }
        public string? Keyword { get; init; }
        public int? CityId { get; init; }
        public string? SortBy { get; init; }
        public decimal? MinPrice { get; init; }
        public decimal? MaxPrice { get; init; }

        /// <summary>Chỉ lấy cụm sân còn sân trống trọn khung [FreeFrom, FreeTo) ngày FreeDate.</summary>
        public DateOnly? FreeDate { get; init; }
        public TimeSpan? FreeFrom { get; init; }
        public TimeSpan? FreeTo { get; init; }
        public bool HasFreeFilter => FreeDate.HasValue && FreeFrom.HasValue && FreeTo.HasValue && FreeTo > FreeFrom;

        /// <summary>Chỉ lấy các cụm sân có Id trong danh sách (vd sân yêu thích).</summary>
        public IReadOnlyCollection<int>? Ids { get; init; }

        public int Page { get; init; } = 1;
        public int PageSize { get; init; } = 12;
        public bool IncludeMap { get; init; } = true;
    }

    /// <summary>Một điểm trên bản đồ kết quả tìm kiếm.</summary>
    public sealed record FacilityMapPoint(int Id, string Name, string Address, string Sport, decimal MinPrice, double? Rating,
        double Lat, double Lng, int CourtId);

    public sealed record FacilitySearchResult(List<FacilityCardDto> Items, int TotalCount, int Page, int TotalPages,
        List<FacilityMapPoint> MapPoints);
}
