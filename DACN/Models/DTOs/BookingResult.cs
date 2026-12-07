namespace DACN.Models.DTOs
{
    public class BookingResult
    {
        public bool IsSuccess { get; set; }
        public string Message { get; set; } = string.Empty;
        public Booking? Booking { get; set; }
        public int? BookingId => Booking?.Id;

        /// <summary>Tất cả đơn được tạo (đặt nhiều sân con 1 lần thì có nhiều đơn cùng mã nhóm).</summary>
        public List<Booking> Bookings { get; set; } = new();

        public static BookingResult Success(Booking booking, string message = "Đặt sân thành công!")
        {
            return new BookingResult
            {
                IsSuccess = true,
                Message = message,
                Booking = booking,
                Bookings = new List<Booking> { booking }
            };
        }

        public static BookingResult Success(List<Booking> bookings, string message)
        {
            return new BookingResult
            {
                IsSuccess = true,
                Message = message,
                Booking = bookings.FirstOrDefault(),
                Bookings = bookings
            };
        }

        public static BookingResult Failure(string message, Booking? booking = null)
        {
            return new BookingResult
            {
                IsSuccess = false,
                Message = message,
                Booking = booking
            };
        }
    }
}
