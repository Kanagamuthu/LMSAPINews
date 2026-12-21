using LMSAPI.DTO;
using LMSAPI.Helpers;
using LMSAPI.Models;
using LMSAPI.Repository;
using log4net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json;
using Razorpay.Api;
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using static LMSAPI.DTO.LessonConverter;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace LMSAPI.Controllers
{
    [ApiController]
    [TypeFilter(typeof(ExceptionFilter))]
    [Route("api/v{version:apiVersion}/[controller]")]
    [ApiVersion("1.0")]
    public class DashboardController : ControllerBase
    {
        private readonly ILoggerManager _logger;
        private readonly IDashboardRepository _dashboardRepository;
        private readonly IStudentsRepository _studentsRepository;
        private readonly IDistributedCache _cache;
        private readonly IConfiguration _configuration;
        private readonly LmsdbNewContext _context;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly EmailService _emailService;


        public DashboardController(ILoggerManager logger, IDashboardRepository dashboardRepository, IStudentsRepository studentsRepository, IDistributedCache cache, IConfiguration configuration, LmsdbNewContext context, IHttpClientFactory httpClientFactory, EmailService emailService)
        {
            _logger = logger;
            _dashboardRepository = dashboardRepository;
            _studentsRepository = studentsRepository;
            _cache = cache;
            _configuration = configuration;
            _context = context;
            _httpClientFactory = httpClientFactory;
            _emailService = emailService;
        }

        #region validate student is validate or not from session
        [Authorize]
        [HttpGet("IsValidStudent")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public IActionResult IsValidStudent()
        {

            var userEmail = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(userEmail))
            {
                _logger.LogWarn("User email not found in session");
                return Unauthorized("User email not found in session");
            }
            var isValidStudent = _dashboardRepository.IsValidStudent(userEmail);
            if (isValidStudent)
            {
                return Ok(new ApiResponse { Success = true, Message = "Account verified", Data = new { isValidStudent = true }, ErrorCode = null });
            }
            else
            {
                return Ok(false);
            }

        }

        #endregion


        #region post-register student info trade & department
        [Authorize]
        [HttpPost("Post-RegisterStudent")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> PostRegisterStudent([FromBody] StudentTradeDepartmentDTO obj)
        {
            var errors = new List<string>
            {
                (obj.edutype == null || obj.edutype <= 0) ? "Education type is required." : null,
                string.IsNullOrWhiteSpace(obj.department_name)  ? "Department is required." : null,
                string.IsNullOrWhiteSpace(obj.batchyear)  ? "Batch year is required." : null,
                string.IsNullOrWhiteSpace(obj.collegename)  ? "College name is required." : null,
                string.IsNullOrWhiteSpace(obj.country)  ? "Country is required." : null,

            };



            errors.RemoveAll(e => e == null);

            if (errors.Count > 0)
                return Ok(new ApiResponse { Success = false, Message = string.Join(", ", errors), Data = "", ErrorCode = "400" });
            var email = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(email))
                return Ok(new ApiResponse { Success = false, Message = "User not found.", Data = "", ErrorCode = "404" });

            var result = await _dashboardRepository.PostRegisterStudentTradeDepartment(email, obj);
            if (result == null)
                return Ok(new ApiResponse { Success = false, Message = "Student not found.", Data = "", ErrorCode = "404" });

            return Ok(new ApiResponse { Success = true, Message = "Education details added successfully.", Data = result, ErrorCode = "200" });

        }

        #endregion

        #region list subjects based on students trade(iti)/department(diploma,engineering) from subject master
        [Authorize]
        [HttpGet("GetSubjectsByStudentTrade")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetSubjectsByStudentTrade()
        {

            //check user email from session
            var userEmail = HttpContext.Session.GetString("UserEmail");
            var tradeID = HttpContext.Session.GetInt32("trade_id");
            int _tradeID = Convert.ToInt16(tradeID);

            if (string.IsNullOrEmpty(userEmail))
            {
                return Ok(new ApiResponse { Success = false, Message = "User email not found in session", Data = null, ErrorCode = "401" });
            }
            else
            {
                var subjects = await _dashboardRepository.GetSubjectsByStudentTrade(userEmail, _tradeID);
                return Ok(new ApiResponse { Success = true, Message = "Subjects fetched successfully", Data = subjects, ErrorCode = "200" });
            }

        }
        #endregion

        #region List all subject which is avilabe
        [Authorize]
        [HttpGet("GetAllSubjects")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetAllSubjects()
        {

            var email = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            //check user email from session
            var userEmail = HttpContext.Session.GetString("UserEmail");
            if (string.IsNullOrEmpty(email))
            {
                return Ok(new ApiResponse { Success = false, Message = "User email not found in session", Data = null, ErrorCode = "401" });
            }
            else
            {
                string cacheKey = $"AllSubjects";
                var cachedSubjects = await _cache.GetStringAsync(cacheKey);
                if (!string.IsNullOrEmpty(cachedSubjects))
                {
                    var getsubjects = System.Text.Json.JsonSerializer.Deserialize<List<TblSubjectMaster>>(cachedSubjects);
                    return Ok(new ApiResponse { Success = true, Message = "Subjects fetched successfully (from cache)", Data = getsubjects });
                }

                var subjects = await _dashboardRepository.GetAllSubjects();

                var cacheOptions = new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1)
                };

                var jsonData = System.Text.Json.JsonSerializer.Serialize(subjects);
                await _cache.SetStringAsync(cacheKey, jsonData, cacheOptions);


                return Ok(new ApiResponse { Success = true, Message = "Subjects fetched successfully", Data = subjects, ErrorCode = null });
            }

        }

        #endregion

        #region add book info per students
        [Authorize]
        [HttpPost("AddBooksToStudent")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> AddBooksToStudent([FromBody] List<int> bookIds)
        {

            //check user email from session
            var userEmail = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userEmail))
            {
                return Ok(new ApiResponse { Success = false, Message = "User email not found in session", Data = null, ErrorCode = "401" });
            }
            else
            {
                var student = await _studentsRepository.GetStudentByEmailAsync(userEmail);
                if (student == null)
                {
                    return Ok(new ApiResponse { Success = false, Message = "Student not found", Data = null, ErrorCode = "404" });
                }

                //validate no of books per student
                int maxBooksAllowed = await _dashboardRepository.GetBookLimitPerStudentAsync();
                int currentBookCount = await _dashboardRepository.GetCurrentBookCountForStudentAsync(Convert.ToInt16(student.StudentUserId));
                if (currentBookCount + bookIds.Count > maxBooksAllowed)
                {
                    return Ok(new ApiResponse
                    {
                        Success = false,
                        Message = $"Book limit exceeded. You can only add {maxBooksAllowed - currentBookCount} more books.",
                        Data = null,
                        ErrorCode = "400"
                    });
                }
                else
                {
                    //add books to student
                    await _dashboardRepository.AddBooksToStudent(userEmail, bookIds);
                    return Ok(new ApiResponse { Success = true, Message = "Books added to student successfully", Data = null, ErrorCode = null });
                }
            }


        }
        #endregion

        #region get list of active trade from Tbl_student_trial_subject
        [Authorize]
        [HttpGet("GetActiveTradesByUserEmail")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetActiveTrades()
        {

            var userEmail = HttpContext.Session.GetString("UserEmail");
            var userID = HttpContext.Session.GetInt32("UserId");
            var _userid = Convert.ToInt64(userID);
            if (string.IsNullOrEmpty(userEmail))
            {
                return Ok(new ApiResponse { Success = false, Message = "User email not found in session", Data = null, ErrorCode = "401" });
            }
            else
            {
                var student = await _studentsRepository.GetStudentByEmailAsync(userEmail);
                if (student == null)
                {
                    return Ok(new ApiResponse { Success = false, Message = "Student not found", Data = null, ErrorCode = "404" });
                }
            }

            //var _listOfSubjects = await _dashboardRepository.GetActiveTradesByUserIDAsync(_userid);
            //var _listOfSubjects = await _dashboardRepository.GetActiveTradesByUserIDAsync(_userid);
            //if (_listOfSubjects != null && _listOfSubjects.Any())
            //{
            //    // There are active trades
            //    foreach (var trade in _listOfSubjects)
            //    {
            //        Console.WriteLine($"Trade ID: {trade.Id}, Book ID: {trade.BookId}");
            //    }
            //}
            //else
            //{
            //    // No active trades
            //    Console.WriteLine("No active trades found for this user.");
            //}




            return Ok();
        }
        #endregion

        #region check trial period for remove content or trade from table from account is verified
        [Authorize]
        [HttpGet("CheckTrialPeriodAndRemoveContent")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> CheckTrialPeriodAndRemoveContent()
        {

            var userId = Convert.ToInt64(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);
            var email = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            var student = await _studentsRepository.GetStudentByEmailAsync(email);

            var trialDays = await _studentsRepository.GetTrialPeriodDaysAsync();
            if (trialDays <= 0)
            {
                return Ok(new ApiResponse(false, "Trial period not configured.", null, StatusCodes.Status400BadRequest.ToString()));
            }

            if (student.AccActiveOn == null)
            {
                return Ok(new ApiResponse(false, "Account not activated.", null, StatusCodes.Status400BadRequest.ToString()));
            }

            var activationDate = student.AccActiveOn.Value;
            var currentDate = DateTime.UtcNow;
            var difference = currentDate - activationDate;
            int daysSinceActivation = (int)difference.TotalDays;
            int daysLeft = trialDays - daysSinceActivation;

            if (daysLeft > 0)
            {
                return Ok(new ApiResponse(true, "Student is in trial period.", new { InTrialPeriod = true, DaysLeft = daysLeft }, StatusCodes.Status200OK.ToString()));
            }
            else
            {
                //set trade active stats is 0 against the user
                var SetInActive = _dashboardRepository.SetInactive(userId);
                //remove Trail button from clients

                return Ok(new ApiResponse(true, "Your trial period has been ended & contents are get limited.", new { InTrialPeriod = false, DaysLeft = 0 }, StatusCodes.Status200OK.ToString()));
            }

        }
        #endregion

        #region Payment
        [Authorize]
        [HttpPost("CreateSubscription")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> CreateSubscription(PaymentPayload model)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(model.Type))
                errors.Add("Type is required.");
            else if (model.packageId == null || model.packageId <= 0)
                errors.Add("packageId is required.");

            if (errors.Any())
                return Ok(new ApiResponse { Success = false, Message = string.Join(",", errors), ErrorCode = "400" });

            var callerId = Convert.ToInt64(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value ?? "0");

            // A subscription may only follow a payment this API has already verified.
            // Verify, CheckOrderStatus and AppleVerify each mark the order 'successful'
            // before activating; a direct call from a client has no such order and is refused.
            // Without this gate the request body's PaymentStatus alone unlocked paid content.
            var verifiedOrder = await _context.CreateOrders
                .Where(o => o.CreatedBy == (int)callerId
                            && o.PackageId == model.packageId
                            && o.Status == "successful")
                .OrderByDescending(o => o.Id)
                .FirstOrDefaultAsync();

            if (verifiedOrder == null)
            {
                _logger.LogWarn($"CreateSubscription refused: no verified payment. UserId {callerId}, PackageId {model.packageId}");
                return Ok(new ApiResponse
                {
                    Success = false,
                    Message = "No verified payment found for this package.",
                    ErrorCode = "402"
                });
            }

            return await ActivateSubscriptionAsync(model, callerId, verifiedOrder.Amount, verifiedOrder.PaymentId);
        }

        /// <summary>
        /// Writes the subscription and its subject activation history. Called directly by the
        /// gateway handlers once they have verified the payment, so the user id and the amount
        /// are passed in rather than read from the request body.
        /// </summary>
        private async Task<IActionResult> ActivateSubscriptionAsync(
            PaymentPayload model, long userId, string amountPaid, string paymentRef)
        {
            string Message = "";

            var getpaymentPackage = await _dashboardRepository.GetpaymentPackage(model.packageId ?? 0);
            var package = getpaymentPackage?.FirstOrDefault();

            if (package?.subjectmaster == null || package.subjectmaster.Count == 0)
            {
                _logger.LogWarn($"ActivateSubscription: package {model.packageId} has no subjects or does not exist.");
                return Ok(new ApiResponse
                {
                    Success = false,
                    Message = "No package found with the given PackageId.",
                    ErrorCode = "404"
                });
            }

            TblUserSubscribeMaster obj = new TblUserSubscribeMaster();
            obj.UserId = userId;
            obj.PackageId = model.packageId;
            obj.Amount = !string.IsNullOrEmpty(amountPaid) ? amountPaid : package.packagemaster.SellingPrice;
            obj.CreatedOn = DateTime.Now;
            obj.TransactionType = "Pay";
            obj.PaymentOn = DateTime.Now;
            obj.PaymentRefNo = !string.IsNullOrEmpty(paymentRef) ? paymentRef : model.PaymentRefNo;
            obj.PaymentStatus = "success";

            await _dashboardRepository.AddUserSubscribeMasterAsync(obj);
            //Message = "Subscription created successfully.";
            //return Ok(new ApiResponse(true, Message, obj, ""));
            //}
            //else
            //{
            //var UserSubscribeMaster = await _dashboardRepository.GetUserSubscribeMasterAsync();
            //var getData = UserSubscribeMaster.Where(x => x.UserSubscribeMaster.Amount == getpaymentPackage?.FirstOrDefault()?.packagemaster.SellingPrice && x.UserSubscribeMaster.UserId == userId && x.UserSubscribeMaster.PaymentStatus == "Pending").FirstOrDefault()?.UserSubscribeMaster ?? new TblUserSubscribeMaster();
            //getData.PaymentOn = DateTime.Now;
            //getData.PaymentRefNo = model.PaymentRefNo;
            //getData.PaymentStatus = model.PaymentStatus;
            //await _dashboardRepository.UpdateUserSubscribeMasterAsync(getData);

            List<TblUserSubjectActivationHistory> obj2 = new List<TblUserSubjectActivationHistory>();

            foreach (var item in package.subjectmaster)
            {
                TblUserSubjectActivationHistory obj1 = new TblUserSubjectActivationHistory();
                var DepartmentId = package.packagedetails.FirstOrDefault(x => x.SubjectId == item.SubjectId)?.DepartmentId;
                obj1.TusmId = obj.UserSubscribeMasterId;
                obj1.SubjectId = Convert.ToInt32(item.SubjectId);
                obj1.SubjectCode = item.SubjectCode;
                obj1.SubjectName = item.SubjectName;
                obj1.SubjectVersion = item.SubjectVersion;
                obj1.UserId = Convert.ToInt32(userId);
                obj1.DepartmentId = DepartmentId;
                obj1.SubjectExpiryDate = DateTime.Now.AddDays(package.packagemaster.PackageDurationDays ?? 0);
                obj1.ActivatedOn = DateTime.Now;
                obj1.ActivatedBy = Convert.ToInt32(userId);
                obj2.Add(obj1);
            }

            await _dashboardRepository.AddUserSubjectActivationHistoryAsync(obj2);
            Message = "Subscription Added successfully";
            return Ok(new ApiResponse(true, Message, obj, ""));
        }
        #endregion

        #region get subject list for dashboard
        [Authorize]
        [HttpGet("GetDashboardSubjects")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetDashboardSubjects(string? SubjectCode)
        {

            var email = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(email))
            {
                return Ok(new ApiResponse { Success = false, Message = "User not logged in", Data = null, ErrorCode = "401" });
            }

            string cacheKey = $"DashboardUniqueSubjects";
            var cachedData = await _cache.GetStringAsync(cacheKey);
            if (!string.IsNullOrEmpty(cachedData))
            {
                var cachedSubjects = System.Text.Json.JsonSerializer.Deserialize<List<DepartmentSubjectDTO>>(cachedData.ToString());
                if (!string.IsNullOrEmpty(SubjectCode))
                    cachedSubjects = cachedSubjects.Where(x => x?.subjectMaster?.SubjectCode == SubjectCode).ToList();
                return Ok(new ApiResponse(true, "Subjects fetched successfully (from cache).", cachedSubjects, ""));
            }

            var subjects = await _dashboardRepository.GetAllDepartmentSubjects();
            var jsonData = System.Text.Json.JsonSerializer.Serialize(subjects);
            if (!string.IsNullOrEmpty(SubjectCode))
                subjects = subjects.Where(x => x?.subjectMaster?.SubjectCode == SubjectCode).ToList();

            var cacheOptions = new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1)
            };
            await _cache.SetStringAsync(cacheKey, jsonData, cacheOptions);


            return Ok(new ApiResponse(true, "Subjects fetched successfully.", subjects, ""));

        }
        #endregion



        #region get All Package list for dashboard
        [Authorize]
        [HttpGet("GetAllPackage")]
        public async Task<IActionResult> GetAllPackage(int? EduType = 0)
        {
            var email = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            //get package id based on user id

            if (EduType <= 0)
            {
                var stddepartment = await _dashboardRepository.GetAllPackageByUserEmailAsync(email);
                EduType = stddepartment.FirstOrDefault()?.EduType ?? 0;
            }

            //get department id based on user email
            if (EduType > 0)
            {
                var res = await _dashboardRepository.GetPackageDetailsByUserEmailAsync(EduType ?? 0);
                return Ok(new ApiResponse { Success = true, Message = "Departments fetched successfully for the user", Data = res, ErrorCode = "200" });
            }
            else
            {
                return Ok(new ApiResponse { Success = false, Message = "There is no package available for the user", Data = "", ErrorCode = "404" });
            }

        }
        #endregion

        #region get Particular Package list 
        [Authorize]
        [HttpPost("GetPackageDetailsPackageId")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetPackageDetails(GetPackageByIdDto PackageId)
        {
            int userId = Convert.ToInt32(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);
            if (PackageId == null || string.IsNullOrEmpty(PackageId.PackageID))
                return Ok(new ApiResponse { Success = false, Message = "PackageId Reuired", Data = "", ErrorCode = "400" });
            else
            {
                var getAllPackage = await _dashboardRepository.GetPackageDetails(PackageId.PackageID, userId);
                if (getAllPackage == null)
                    return Ok(new ApiResponse(false, "No package found with the given PackageId.", "", errorCode: "404"));
                else

                    return Ok(new ApiResponse(true, "Packages details fetched successfully.", getAllPackage, errorCode: "200"));

            }
        }
        #endregion
        //04/11/2025
        #region list the degrees
        [Authorize]
        [HttpGet("GetAllDegrees")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetAllDegrees()
        {

            var email = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var degrees = new List<TblDegreeMaster>();
            if (string.IsNullOrEmpty(email))
            {
                return Ok(new ApiResponse { Success = false, Message = "User not logged in", Data = null, ErrorCode = "401" });
            }
            else
            {
                string cacheKey = $"AllDegrees";
                var cachedDegrees = await _cache.GetStringAsync(cacheKey);
                if (!string.IsNullOrEmpty(cachedDegrees))
                {
                    var getdegrees = System.Text.Json.JsonSerializer.Deserialize<List<TblDegreeMaster>>(cachedDegrees);
                    return Ok(new ApiResponse { Success = true, Message = "Degrees fetched successfully.", Data = getdegrees });
                }
                degrees = await _dashboardRepository.GetAllDegrees();
                var cacheOptions = new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1)
                };
                var jsonData = System.Text.Json.JsonSerializer.Serialize(degrees);
                await _cache.SetStringAsync(cacheKey, jsonData, cacheOptions);

            }
            return Ok(new ApiResponse { Success = true, Message = "Degrees fetched successfully.", Data = degrees, ErrorCode = null });


        }
        #endregion

        //#region user subject trail periods information
        //[HttpPost("AddSubjectToStudent")]
        //[ProducesResponseType(StatusCodes.Status200OK)]
        //[ProducesResponseType(StatusCodes.Status400BadRequest)]
        //[ProducesResponseType(StatusCodes.Status401Unauthorized)]
        //[ProducesResponseType(StatusCodes.Status500InternalServerError)]
        //public async Task<IActionResult> AddSubjectToStudent([FromBody] List<int> subjectId)
        //{
        //    try
        //    {
        //        //check user email from session
        //        var userEmail = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        //        if (string.IsNullOrEmpty(userEmail))
        //        {
        //            return Ok(new ApiResponse { Success = false, Message = "User email not found in session", Data = null, ErrorCode = "401" });
        //        }
        //        else
        //        {
        //            var student = await _studentsRepository.GetStudentByEmailAsync(userEmail);
        //            if (student == null)
        //            {
        //                return Ok(new ApiResponse { Success = false, Message = "Student not found", Data = null, ErrorCode = "404" });
        //            }

        //            //validate no of books per student
        //            int maxBooksAllowed = await _dashboardRepository.GetBookLimitPerStudentAsync();
        //            int currentBookCount = await _dashboardRepository.GetCurrentBookCountForStudentforTrailAsync(Convert.ToInt16(student.StudentUserId));
        //            if (currentBookCount + subjectId.Count > maxBooksAllowed)
        //            {
        //                return Ok(new ApiResponse { Success = false, Message = $"Book limit exceeded. You can only add {maxBooksAllowed - currentBookCount} more books.", Data = null, ErrorCode = "400" });
        //            }
        //            else
        //            {
        //                //add books to student
        //                await _dashboardRepository.AddBooksToStudent(userEmail, subjectId);
        //                return Ok(new ApiResponse { Success = true, Message = "Books added to student successfully", Data = null, ErrorCode = null });
        //            }
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        _logger.LogError(ex, "Error occurred in AddBooksToStudent method");
        //        return StatusCode(500, "Internal server error");
        //    }

        //}
        //#endregion

        [HttpPost("TrailSubscription")]
        [Authorize]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> TrailSubscription(PaymentPayload model)
        {
            string Message = ""; var errors = new List<string>();


            if (model.packageId == null || model.packageId <= 0)
                errors.Add("packageId is required.");

            if (errors.Any())
                return Ok(new ApiResponse { Success = false, Message = string.Join(",", errors), ErrorCode = "400" });

            var getpaymentPackage = await _dashboardRepository.GetpaymentPackage(model.packageId ?? 0);
            var userId = Convert.ToInt64(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);

            var trialPackage = getpaymentPackage?.FirstOrDefault();
            if (trialPackage?.subjectmaster == null || trialPackage.subjectmaster.Count == 0)
            {
                return Ok(new ApiResponse
                {
                    Success = false,
                    Message = "No package found with the given PackageId.",
                    ErrorCode = "404"
                });
            }

            // A trial is once per package per user - otherwise it can be re-claimed indefinitely.
            var alreadyTrialled = await _context.TblUserSubscribeMasters
                .AnyAsync(x => x.UserId == userId
                               && x.PackageId == model.packageId
                               && x.TransactionType == "Trail");

            if (alreadyTrialled)
            {
                return Ok(new ApiResponse
                {
                    Success = false,
                    Message = "A trial has already been used for this package.",
                    ErrorCode = "409"
                });
            }

            TblUserSubscribeMaster obj = new TblUserSubscribeMaster();
            obj.UserId = userId;
            obj.PackageId = model.packageId;
            obj.Amount = getpaymentPackage?.FirstOrDefault()?.packagemaster.SellingPrice;
            obj.PaymentStatus = "success";
            obj.CreatedOn = DateTime.Now;
            obj.PaymentOn = DateTime.Now;
            obj.TransactionType = "Trail";

            await _dashboardRepository.AddUserSubscribeMasterAsync(obj);

            List<TblUserSubjectActivationHistory> obj2 = new List<TblUserSubjectActivationHistory>();

            foreach (var item in trialPackage.subjectmaster)
            {
                TblUserSubjectActivationHistory obj1 = new TblUserSubjectActivationHistory();
                var DepartmentId = trialPackage.packagedetails.FirstOrDefault(x => x.SubjectId == item.SubjectId)?.DepartmentId;
                obj1.TusmId = obj.UserSubscribeMasterId;
                obj1.SubjectId = Convert.ToInt32(item.SubjectId);
                obj1.SubjectCode = item.SubjectCode;
                obj1.SubjectName = item.SubjectName;
                obj1.SubjectVersion = item.SubjectVersion;
                obj1.UserId = Convert.ToInt32(userId);
                obj1.DepartmentId = DepartmentId;
                if (obj.PaymentStatus.ToLower() == "success")
                {
                    //var activeDate = await _dashboardRepository.GetActiveOnDateByUserId(userId);
                    //var trialDays = await _dashboardRepository.GetTrialPeriodDaysAsync();
                    //obj1.SubjectExpiryDate = (activeDate ?? DateTime.Now).AddDays(trialDays);

                    var activeDate = _context.TblStudentUserMasters.FirstOrDefault(x => x.StudentUserId == userId)?.TrailExpiryDate ?? DateTime.Now;
                    obj1.SubjectExpiryDate = activeDate;

                    obj1.ActivatedOn = DateTime.Now;
                    obj1.ActivatedBy = Convert.ToInt32(userId);
                }
                obj2.Add(obj1);


            }
            await _dashboardRepository.AddUserSubjectActivationHistoryAsync(obj2);
            Message = "Subscription Added successfully";
            return Ok(new ApiResponse(true, Message, obj, ""));
        }

        [Authorize]
        [HttpGet("GetDepartmentMaster")]
        public async Task<IActionResult> GetDepartmentMaster()
        {
            var registerList = await _dashboardRepository.GetRegisterDropdwonList();
            return Ok(new ApiResponse(true, "Department list fetched successfully.", registerList, ""));
        }

        #region get education list
        [Authorize]
        [HttpGet("GetEducationTypeList")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetEducationTypeList()
        {
            var educationTypeList = await _dashboardRepository.GetEducationTypeListAsync();
            return Ok(new ApiResponse(true, "Education type list fetched successfully.", educationTypeList, ""));
        }
        #endregion

        #region get country list
        [Authorize]
        [HttpGet("GetCountryList")]
        public async Task<IActionResult> GetCountryList()
        {
            var countryList = await _dashboardRepository.GetCountryListAsync();
            return Ok(new ApiResponse(true, "Country list fetched successfully.", countryList, "200"));
        }
        #endregion


        #region get student purchase item list
        [Authorize]
        [HttpGet("GetUserPurchaseItems")]
        public async Task<IActionResult> GetUserPurchaseItems()
        {
            var userId = Convert.ToInt64(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);
            var result = await _dashboardRepository.GetUserPurchaseExpiryAsync(userId);
            if (result == null || result.Count == 0)
                return Ok(new ApiResponse(false, "No purchase items found for the user.", "", "404"));
            else
                return Ok(new ApiResponse(true, "User purchase items fetched successfully.", result, "200"));
        }
        #endregion


        [Authorize]
        [HttpPost("CreateOrder")]
        public async Task<IActionResult> CreateOrder(PaymentRequest req)
        {
            var userId = Convert.ToInt32(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);
            var AdminUrl = _context.TblAppConfigs.FirstOrDefault(x => x.ConfigKey == "Admin_URL")?.ConfigValue;
            var razorpayKey = _configuration["razorpay:key"];
            var razorpaySecret = _configuration["razorpay:secret"];
            //var email = _configuration["razorpay:email"];
            //var phone = _configuration["razorpay:phone"];
            var client = new Razorpay.Api.RazorpayClient(razorpayKey, razorpaySecret);

            var GetPackage = _context.TblPackageMasters.FirstOrDefault(x => x.PackageId == req.ProductId);
            var Getstudent = _context.TblStudentUserMasters.FirstOrDefault(x => x.StudentUserId == userId);

            if (GetPackage == null)
                return Ok(new ApiResponse(false, "No package found with the given PackageId.", null, "404"));

            if (Getstudent == null)
                return Ok(new ApiResponse(false, "Student not found.", null, "404"));

            var price = Convert.ToDouble(GetPackage.SellingPrice ?? "0") * 100;

            if (price <= 0)
                return Ok(new ApiResponse(false, "This package has no payable price configured.", null, "400"));

            var options = new Dictionary<string, object>
            {
                  { "amount", price }, // amount in paise
                  { "currency", "INR" },
                  { "receipt", "order_rcptid_" + req.ProductId },
                  { "payment_capture", 0 }
            };
            Razorpay.Api.Order order = client.Order.Create(options);
            //cerate a record in databse with order details and status as created
            var res = await _dashboardRepository.CreateRazorpayOrderRecord(req.ProductId, order?["id"]?.ToString(), userId, "created");
            return Ok(new
            {
                success = true,
                orderId = order["id"].ToString(),
                key = razorpayKey,
                email = Getstudent.EmailId,
                phone = Getstudent.CountryCode + "-" + Getstudent.Mobile,
                amount = price,
                checkoutUrl = $"{AdminUrl}payment/checkout?orderId={order["id"]}&productId={req.ProductId}&email={Getstudent.EmailId}&phone={Getstudent.CountryCode + "-" + Getstudent.Mobile}"
            });
        }

        [Authorize]
        [HttpPost("Verify")]
        public async Task<IActionResult> VerifyPayment([FromBody] VerifyRequest req)
        {
            var userId = Convert.ToInt32(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);

            var razorpayKey = _configuration["razorpay:key"];
            var razorpaySecret = _configuration["razorpay:secret"];

            var client = new Razorpay.Api.RazorpayClient(razorpayKey, razorpaySecret);

            var attributes = new Dictionary<string, string>
             {
         { "razorpay_order_id", req.OrderId },
         { "razorpay_payment_id", req.PaymentId },
         { "razorpay_signature", req.Signature }
            };

            bool isValid = Razorpay.Api.Utils.ValidatePaymentSignature(attributes);

            if (isValid)
            {
                //update payment status in database as successful
                var res = await _dashboardRepository.UpdateRazorpayOrderStatus(req.OrderId, req.PaymentId, req.Signature, userId, "successful");

                if (res == null)
                    return Ok(new ApiResponse(false, "Order not found.", null, "404"));

                // Verification is idempotent: a replayed payload must not grant a second
                // subscription or extend access.
                var already = await _context.TblUserSubscribeMasters
                    .AnyAsync(x => x.UserId == userId
                                   && x.PackageId == res.PackageId
                                   && x.PaymentRefNo == req.PaymentId);

                if (already)
                    return Ok(new ApiResponse(true, "Payment already verified.", null, "200"));

                PaymentPayload obj = new PaymentPayload();
                obj.packageId = res.PackageId;
                obj.PaymentRefNo = req.PaymentId;
                obj.PaymentStatus = "success";
                obj.Type = "insert";
                var subscriptionResult = await ActivateSubscriptionAsync(obj, userId, res.Amount, req.PaymentId);
                var data = (subscriptionResult as ObjectResult)?.Value is ApiResponse ar ? ar.Data : null;

                await SendPurchaseEmailAsync(userId, res.PackageId, req.OrderId, req.PaymentId, res.Amount);

                return Ok(new ApiResponse(true, "Payment verified successfully.", data, "200"));
            }
            return BadRequest(new ApiResponse(false, "Signature mismatch", null, "400"));
        }

        [AllowAnonymous]
        [HttpPost("CheckOrderStatus")]
        public async Task<IActionResult> CheckOrderStatus(OrderStatus order)
        {
            string key = _configuration["razorpay:key"];
            string secret = _configuration["razorpay:secret"];

            var getUrl = _context.TblAppConfigs.FirstOrDefault(x => x.ConfigKey == "GetRazorPay_Order_URL")?.ConfigValue;

            var client = new HttpClient();
            var authToken = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{key}:{secret}"));

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", authToken);

            var response = await client.GetAsync($"{getUrl}{order.OrderId}/payments");

            var content = await response.Content.ReadAsStringAsync();
            dynamic payments = JsonConvert.DeserializeObject(content);

            foreach (var req in payments.items)
            {
                var paymentId = DynText(req.id);
                var paymentStatus = DynText(req.status);

                // Razorpay reports refunds two different ways:
                //   full    -> status becomes "refunded"
                //   partial -> status STAYS "captured", amount_refunded > 0
                // So the refund check has to run before the captured check below,
                // or a partially refunded payment would be read as a fresh sale.
                var amountRefundedPaise = DynNumber(req.amount_refunded);   // paise
                var refundStatus = DynText(req.refund_status);              // null|partial|full

                if (paymentStatus == "refunded" || amountRefundedPaise > 0)
                {
                    var refundMessage = await HandleRefundAsync(
                        order, paymentId, paymentStatus, amountRefundedPaise, refundStatus);

                    return Ok(new ApiResponse(true, refundMessage, new
                    {
                        orderId = order.OrderId,
                        paymentId,
                        paymentStatus,
                        refundStatus,
                        refundedAmount = amountRefundedPaise / 100m
                    }, "200"));
                }

                if (paymentStatus == "authorized" || paymentStatus == "captured")
                {
                    var getUserId = Convert.ToInt32(order.userId);

                    
                    var getSubscription = await (from usm in _context.TblUserSubscribeMasters
                                                 join ah in _context.TblUserSubjectActivationHistories on usm.UserSubscribeMasterId equals ah.TusmId
                                                 where usm.PackageId == order.PackageId && usm.UserId == order.userId && ah.SubjectExpiryDate != null && ah.SubjectExpiryDate.Value.Date >= DateTime.Now.Date orderby ah.SubjectExpiryDate descending
                                                 select usm).FirstOrDefaultAsync();

                    var message = $"Update on the admin side.\nStatus : {req.status}";
                    if (getSubscription != null)
                        message = $"Update on the admin side.\nStatus : {req.status}\nRemarks: {message}";


                    var res = await _dashboardRepository.UpdateRazorpayOrderStatus(order.OrderId, Convert.ToString(req.id), message, order.userId, "successful");

                    if (res == null)
                        continue;

                    if (getSubscription == null)
                    {
                        // The order row owns the truth about who paid; this endpoint is anonymous,
                        // so never trust the caller-supplied userId for the activation itself.
                        var ownerId = res.CreatedBy ?? order.userId;

                        PaymentPayload obj = new PaymentPayload();
                        obj.packageId = res.PackageId;
                        obj.PaymentRefNo = Convert.ToString(req.id);
                        obj.PaymentStatus = "success";
                        obj.Type = "insert";
                        var subscriptionResult = await ActivateSubscriptionAsync(obj, ownerId, res.Amount, Convert.ToString(req.id));

                        //await SendPurchaseEmailAsync(ownerId, res.PackageId, order.OrderId, Convert.ToString(req.id), res.Amount);
                    }
                    return Ok(new ApiResponse(true, "Payment verified successfully.", null, "200")); ;
                }
                else
                {
                    var orderUpdate = await _context.CreateOrders.Where(x => x.OrderId == order.OrderId).FirstOrDefaultAsync();
                    if (orderUpdate != null)
                    {
                        orderUpdate.Status = req.status;
                        orderUpdate.UpdatedBy = order.userId;
                        orderUpdate.UpdatedDate = DateTime.Now;
                        await _context.SaveChangesAsync();
                    }
                }
            }

            return Ok(new ApiResponse(true, "Payment verified successfully.", null, "200"));
        }

        #region refund
        /// <summary>
        /// Records a Razorpay refund and, for a full refund, withdraws the access the
        /// payment bought. Idempotent: CheckOrderStatus is a poll, so the same refunded
        /// payment arrives here repeatedly and must only be applied once.
        /// </summary>
        private async Task<string> HandleRefundAsync(OrderStatus order, string paymentId,
            string paymentStatus, long amountRefundedPaise, string refundStatus)
        {
            // "full" when Razorpay says so, or when the payment itself is refunded.
            var isFullRefund = string.Equals(refundStatus, "full", StringComparison.OrdinalIgnoreCase)
                               || string.Equals(paymentStatus, "refunded", StringComparison.OrdinalIgnoreCase);

            var orderRow = await _context.CreateOrders
                .FirstOrDefaultAsync(x => x.OrderId == order.OrderId);

            if (orderRow == null)
            {
                _logger.LogWarn($"Refund for unknown order {order.OrderId} (payment {paymentId}).");
                return "Refund seen, but the order is not in this system.";
            }

            // The order row owns the truth about who paid - this endpoint is anonymous,
            // so the caller-supplied userId is never trusted for the refund itself.
            var ownerId = orderRow.CreatedBy ?? order.userId;

            // Prefer the exact payment, then fall back to this owner's paid subscription
            // for the package (orders written before payment_ref_no was recorded).
            var subscription = await _context.TblUserSubscribeMasters
                                   .FirstOrDefaultAsync(x => x.PaymentRefNo == paymentId)
                               ?? await _context.TblUserSubscribeMasters
                                   .Where(x => x.UserId == ownerId
                                               && x.PackageId == orderRow.PackageId
                                               && x.PaymentStatus == "success")
                                   .OrderByDescending(x => x.CreatedOn)
                                   .FirstOrDefaultAsync();

            // Already applied? Say so and change nothing.
            if (subscription?.RefundOn != null)
                return "Refund was already recorded for this payment.";

            var rupees = amountRefundedPaise / 100m;

            if (subscription != null)
            {
                subscription.RefundOn = DateTime.Now;
                subscription.RefundAmount = (int)Math.Round(rupees, MidpointRounding.AwayFromZero);
                subscription.RefundBy = ownerId;

                if (isFullRefund)
                {
                    // A partial refund leaves the sale standing; only a full one undoes it.
                    subscription.PaymentStatus = "refunded";

                    // Withdraw access. Rows are expired rather than deleted so the
                    // entitlement history stays auditable.
                    //
                    // Dated to YESTERDAY on purpose: the live-subscription checks compare
                    // on .Date, so an expiry of "today" would still read as active for the
                    // rest of the day and leave the content reachable after a refund.
                    var expireOn = DateTime.Now.Date.AddDays(-1);

                    var entitlements = await _context.TblUserSubjectActivationHistories
                        .Where(h => h.TusmId == subscription.UserSubscribeMasterId)
                        .ToListAsync();

                    foreach (var h in entitlements)
                        h.SubjectExpiryDate = expireOn;

                    _logger.LogInfo($"Refund {paymentId}: revoked {entitlements.Count} entitlement(s) "
                                    + $"for user {ownerId}, package {orderRow.PackageId}.");
                }
            }
            else
            {
                _logger.LogWarn($"Refund {paymentId} on order {order.OrderId}: no matching "
                                + "subscription found, so only the order was marked.");
            }

            orderRow.Status = isFullRefund ? "refunded" : "partially_refunded";
            if (string.IsNullOrWhiteSpace(orderRow.PaymentId))
                orderRow.PaymentId = paymentId;
            orderRow.UpdatedBy = (int?)ownerId;
            orderRow.UpdatedDate = DateTime.Now;

            await _context.SaveChangesAsync();

            _logger.LogInfo($"Refund recorded. Order {order.OrderId}, payment {paymentId}, "
                            + $"{(isFullRefund ? "full" : "partial")}, Rs {rupees}.");

            return isFullRefund
                ? $"Refund of Rs {rupees} recorded and access withdrawn."
                : $"Partial refund of Rs {rupees} recorded; access is unchanged.";
        }

        /// <summary>Reads Razorpay's dynamic JSON without throwing on a missing field.</summary>
        private static string DynText(dynamic value)
        {
            try { return value == null ? string.Empty : (Convert.ToString(value) ?? string.Empty); }
            catch { return string.Empty; }
        }

        private static long DynNumber(dynamic value)
        {
            try
            {
                // Typed explicitly: the argument is dynamic, so the call binds at
                // runtime and 'var' here would leave the out variable uninferable.
                string text = DynText(value);
                long parsed;
                return long.TryParse(text, out parsed) ? parsed : 0L;
            }
            catch { return 0L; }
        }
        #endregion

        [Authorize]
        [HttpPost("ReadTimeHistory")]
        public IActionResult ReadTimeHistory(TimehistoryDTO history)
        {
            var userId = Convert.ToInt32(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);
            var getChapters = _context?.SubjectChapters?.FirstOrDefault(c => c.ChapterId == history.ChapterId);

            // Without the chapter we cannot resolve SubjectId/UnitId, and a row with those
            // null is invisible to every progress report that reads it.
            if (getChapters == null)
                return Ok(new ApiResponse(false, "Chapter not found.", null, "404"));

            ReadTimeHistory obj = new ReadTimeHistory();
            obj.SubjectId = getChapters?.SubjectId;
            obj.UnitId = getChapters?.UnitId;
            obj.ChapterId = history.ChapterId;
            obj.Readby = userId;
            obj.ReadTime = history.Time;
            obj.CreatedDate = DateTime.Now;
            obj.Status = true;


            _context.ReadTimeHistories.Add(obj);
            _context.SaveChanges();

            return Ok(new ApiResponse(true, "Read time added successfully.", obj, "200"));
        }



        //Apple Payment Verification
        #region
        [Authorize]
        [HttpPost("AppleVerify")]
        public async Task<IActionResult> AppleVerify([FromBody] IapVerifyRequest req)
        {
            var userId = Convert.ToInt32(User.Claims.FirstOrDefault(c => c.Type == "UserId")?.Value);
            if (req?.platform?.ToLower() != "ios")
                return BadRequest("Invalid platform");

            if (string.IsNullOrEmpty(req?.receipt))
                return BadRequest("Receipt missing");


            var appleResult = await VerifyWithApple(req.receipt);

            if (!appleResult.IsValid)
                return BadRequest(new { success = false, message = "Invalid receipt" });

            var getPackageId = req.productId.ToLower().Replace("apple_", "") ?? "0";
            var PackageId = Convert.ToInt32(getPackageId);
            var order = new CreateOrder
            {
                PackageId = PackageId,
                //OrderId = req.TransactionId,
                PaymentId = req.transactionId,
                Signature = req.receipt,

                CreatedBy = userId,
                CreatedDate = DateTime.Now,
                Status = "successful",
                Amount = req.price,

            };
            _context.CreateOrders.Add(order);
            await _context.SaveChangesAsync();

            PaymentPayload objs = new PaymentPayload();
            objs.packageId = PackageId;
            objs.PaymentRefNo = req.transactionId;
            objs.price = req.price;
            objs.PaymentStatus = "success";
            objs.Type = "insert";
            var subscriptionResult = await ActivateSubscriptionAsync(objs, userId, req.price, req.transactionId);

            // Apple has no Razorpay order id; the App Store transaction id is the payment reference.
            await SendPurchaseEmailAsync(userId, PackageId, order.OrderId, req.transactionId, req.price);

            return Ok(new { success = true });
        }


        [Authorize]
        [HttpGet("VerifyWithApple")]
        private async Task<AppleVerifyResult> VerifyWithApple(string receiptData)
        {
            var AppConfig = _context.TblAppConfigs.ToList();
            var password = AppConfig.FirstOrDefault(x => x.ConfigKey == "Apple_AppPassword")?.ConfigValue;
            var ProdctionVerifyUrl = AppConfig.FirstOrDefault(x => x.ConfigKey == "Apple_ProdctionVerifyReceipt")?.ConfigValue;
            var SandboxVerifyUrl = AppConfig.FirstOrDefault(x => x.ConfigKey == "Apple_SandboxVerifyReceipt")?.ConfigValue;

            var client = _httpClientFactory.CreateClient();

            var requestBody = new Dictionary<string, object>
            {
                { "receipt-data", receiptData },
                { "password", password }
            };

            var json = JsonConvert.SerializeObject(requestBody);

            // 🔥 Production endpoint
            var response = await client.PostAsync(ProdctionVerifyUrl, new StringContent(json, Encoding.UTF8, "application/json"));

            var result = await response.Content.ReadAsStringAsync();
            var data = JsonConvert.DeserializeObject<AppleVerifyResponse>(result);

            // 🔥 Handle sandbox case
            if (data?.status == 21007)
            {
                response = await client.PostAsync(SandboxVerifyUrl, new StringContent(json, Encoding.UTF8, "application/json"));

                result = await response.Content.ReadAsStringAsync();
                data = JsonConvert.DeserializeObject<AppleVerifyResponse>(result);
            }

            if (data?.status != 0)
                return new AppleVerifyResult { IsValid = false };

            var latest = data.receipt?.in_app?.LastOrDefault();

            if (latest == null)
                return new AppleVerifyResult { IsValid = false };

            return new AppleVerifyResult
            {
                IsValid = true,
                ProductId = latest.product_id
            };
        }
        #endregion



        #region purchase confirmation mail
        // Sends the "Purchase confirmation template" mail after a payment has been verified.
        // Never throws: a mail failure must not fail an already-captured payment, so problems are
        // logged and reported back as a message instead.
        [HttpGet("SendPurchaseEmailAsync")]
        public async Task<string> SendPurchaseEmailAsync(long? userId, int? packageId, string? orderId, string? paymentId, string? amountPaid)
        {
            try
            {
                var template = await _context.EmailTemplates
                    .Where(x => x.Name == "Purchase Confirmation" && x.Isdelete == true)
                    .FirstOrDefaultAsync();

                if (template == null)
                    return "Purchase confirmation template not found";

                var student = await _context.TblStudentUserMasters
                    .FirstOrDefaultAsync(x => x.StudentUserId == userId);

                if (student == null || string.IsNullOrWhiteSpace(student.EmailId))
                    return "Student email not found";

                var package = await _context.TblPackageMasters
                    .FirstOrDefaultAsync(x => x.PackageId == packageId);

                if (package == null)
                    return "Package not found";

                // Furthest expiry activated for this user against this package, plus the
                // recorded payment time (CheckOrderStatus can poll well after the payment).
                var activation = await (from usm in _context.TblUserSubscribeMasters
                                        join sah in _context.TblUserSubjectActivationHistories
                                            on usm.UserSubscribeMasterId equals sah.TusmId
                                        where usm.UserId == userId && usm.PackageId == packageId
                                        orderby sah.SubjectExpiryDate descending
                                        select new { sah.SubjectExpiryDate, usm.PaymentOn }).FirstOrDefaultAsync();

                var accessTill = activation?.SubjectExpiryDate;
                var paymentOn = activation?.PaymentOn ?? DateTime.Now;

                // Education and department of the thing actually bought. Tbl_package_master
                // leaves department_id null, so the sale's department comes from
                // Tbl_package_details; the education is that department's degree.
                var sold = await (from pd in _context.TblPackageDetails
                                  join dm in _context.TblDepartmentMasters
                                      on pd.DepartmentId equals dm.DepartmentId
                                  join et in _context.TblEducationTypes
                                      on dm.DegreeId equals et.EduId into edu
                                  from et in edu.DefaultIfEmpty()
                                  where pd.PackageId == packageId
                                  select new { dm.DepartmentName, EducationName = et.EduDes })
                                 .FirstOrDefaultAsync();

                // Fall back to the student's own profile when the package has no department.
                var departmentName = sold?.DepartmentName ?? student.DepartmentName;
                var educationName = sold?.EducationName
                                    ?? await _context.TblEducationTypes
                                           .Where(x => x.EduId == student.EduType)
                                           .Select(x => x.EduDes)
                                           .FirstOrDefaultAsync();

                var packageName = package.PackageDisplayName ?? package.PackageName ?? "";
                var sellingPrice = package.SellingPrice ?? "0";

                string body = template.Content ?? "";
                body = body.Replace("{userName}", Encode(student.Username ?? student.UserFirstName));
                body = body.Replace("{EducationName}", Encode(educationName));
                body = body.Replace("{DepartmentName}", Encode(departmentName));
                body = body.Replace("{PackageName}", Encode(packageName));
                body = body.Replace("{PackageCode}", Encode(package.PackageCode));
                body = body.Replace("{OrderId}", Encode(orderId));
                body = body.Replace("{PaymentId}", Encode(paymentId));
                body = body.Replace("{PaymentDate}", paymentOn.ToString("dd-MMM-yyyy"));
                body = body.Replace("{AccessTill}", accessTill.HasValue ? accessTill.Value.ToString("dd-MMM-yyyy") : "-");
                body = body.Replace("{Price}", Encode(sellingPrice));
                body = body.Replace("{Total}", Encode(string.IsNullOrWhiteSpace(amountPaid) ? sellingPrice : amountPaid));

                string emailSubject = (template.Subject ?? "Your LearnEngg purchase is confirmed")
                    .Replace("{PackageName}", packageName)
                    .Replace("{OrderId}", orderId ?? "-");

                // Blind copies, purchase confirmation only. Configured in appsettings
                // at SmtpSettings:Bcc; an empty or missing array sends no copies.
                // Only this call passes bcc - OTP and ticket mails do not.
                var bcc = _configuration.GetSection("SmtpSettings:Bcc").Get<string[]>()
                          ?? Array.Empty<string>();

                var sent = await _emailService.SendEmailAsync(student.EmailId.Trim(), emailSubject, body, bcc);
                if (!sent)
                {
                    _logger.LogError($"Purchase confirmation mail failed to send. UserId: {userId}, PackageId: {packageId}, OrderId: {orderId}");
                    return "Purchase confirmation email could not be sent";
                }

                _logger.LogInfo($"Purchase confirmation mail sent to {student.EmailId} for PackageId: {packageId}, OrderId: {orderId}");
                return "Purchase confirmation email sent successfully";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error building purchase confirmation mail. UserId: {userId}, PackageId: {packageId}, OrderId: {orderId}");
                return "Purchase confirmation email could not be sent";
            }

            // Values land inside HTML, so escape them rather than trusting the stored text.
            static string Encode(string? value) =>
                string.IsNullOrWhiteSpace(value) ? "-" : System.Net.WebUtility.HtmlEncode(value);
        }
        #endregion
    }
}
