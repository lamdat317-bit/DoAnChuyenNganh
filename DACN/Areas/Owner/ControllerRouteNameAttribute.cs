using System;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace DACN.Areas.Owner
{
    /// <summary>
    /// Đặt tên controller dùng khi định tuyến và tìm view, độc lập với tên lớp. Nhờ vậy nhiều lớp cùng phục vụ /Owner/Facility/...:
    /// chia nhỏ mã nguồn mà không đổi đường dẫn đã lưu trong thông báo, email và dấu trang của người dùng.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ControllerRouteNameAttribute : Attribute, IControllerModelConvention
    {
        private readonly string _name;

        public ControllerRouteNameAttribute(string name) => _name = name;

        public void Apply(ControllerModel controller) => controller.ControllerName = _name;
    }
}
