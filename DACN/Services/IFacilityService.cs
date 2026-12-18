using System.Collections.Generic;
using System.Threading.Tasks;
using DACN.Models;
using DACN.Models.ViewModels;

namespace DACN.Services
{
    public interface IFacilityService
    {
        Task<HomeViewModel> GetHomeDataAsync();
        Task<FacilitySearchResult> SearchAsync(FacilitySearchQuery query);
        Task<List<Facility>> GetOwnerFacilitiesAsync(string ownerId);
        Task<Facility?> GetFacilityDetailAsync(int facilityId);
    }
}
