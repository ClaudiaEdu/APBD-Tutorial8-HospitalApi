using HospitalApi.Data;
using HospitalApi.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalApi.Controllers;

[ApiController]
[Route("api/patients")]
public class PatientsController : ControllerBase
{
    private readonly HospitalDbContext _context;

    public PatientsController(HospitalDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<PatientResponseDto>>> GetPatients([FromQuery] string? search)
    {
        IQueryable<Patient> query = _context.Patients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(patient => patient.Admissions)
                .ThenInclude(admission => admission.Ward)
            .Include(patient => patient.BedAssignments)
                .ThenInclude(assignment => assignment.Bed)
                    .ThenInclude(bed => bed.BedType)
            .Include(patient => patient.BedAssignments)
                .ThenInclude(assignment => assignment.Bed)
                    .ThenInclude(bed => bed.Room)
                        .ThenInclude(room => room.Ward);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(patient =>
                EF.Functions.Like(patient.FirstName, pattern) ||
                EF.Functions.Like(patient.LastName, pattern));
        }

        var patients = await query
            .OrderBy(patient => patient.Pesel)
            .Select(patient => ToPatientResponse(patient))
            .ToListAsync();

        return Ok(patients);
    }

    [HttpPost("{pesel}/bedassignments")]
    public async Task<ActionResult<BedAssignmentResponseDto>> AssignBed(
        string pesel,
        [FromBody] CreateBedAssignmentRequestDto request)
    {
        if (request.To.HasValue && request.To <= request.From)
        {
            return BadRequest("Data końca przypisania musi być późniejsza niż data początku.");
        }

        var patientExists = await _context.Patients.AnyAsync(patient => patient.Pesel == pesel);
        if (!patientExists)
        {
            return NotFound($"Nie znaleziono pacjenta o numerze PESEL {pesel}.");
        }

        var bedTypeExists = await _context.BedTypes.AnyAsync(bedType => bedType.Name == request.BedType);
        if (!bedTypeExists)
        {
            return NotFound($"Nie znaleziono typu łóżka: {request.BedType}.");
        }

        var wardExists = await _context.Wards.AnyAsync(ward => ward.Name == request.Ward);
        if (!wardExists)
        {
            return NotFound($"Nie znaleziono oddziału: {request.Ward}.");
        }

        var requestedTo = request.To ?? new DateTime(9999, 12, 31);

        var bed = await _context.Beds
            .Include(b => b.BedType)
            .Include(b => b.Room)
                .ThenInclude(room => room.Ward)
            .Where(b => b.BedType.Name == request.BedType && b.Room.Ward.Name == request.Ward)
            .Where(b => !b.BedAssignments.Any(assignment =>
                assignment.From < requestedTo &&
                (assignment.To == null || assignment.To > request.From)))
            .OrderBy(b => b.Id)
            .FirstOrDefaultAsync();

        if (bed is null)
        {
            return NotFound(
                $"Brak wolnego łóżka typu {request.BedType} na oddziale {request.Ward} w podanym terminie.");
        }

        var assignment = new BedAssignment
        {
            PatientPesel = pesel,
            BedId = bed.Id,
            From = request.From,
            To = request.To
        };

        _context.BedAssignments.Add(assignment);
        await _context.SaveChangesAsync();

        return Created(
            $"/api/patients/{pesel}/bedassignments/{assignment.Id}",
            new BedAssignmentResponseDto(
                assignment.Id,
                assignment.PatientPesel,
                assignment.From,
                assignment.To,
                ToBedResponse(bed)));
    }

    private static PatientResponseDto ToPatientResponse(Patient patient)
    {
        return new PatientResponseDto(
            patient.Pesel,
            patient.FirstName,
            patient.LastName,
            patient.Age,
            patient.Sex ? "Male" : "Female",
            patient.Admissions
                .OrderBy(admission => admission.Id)
                .Select(ToAdmissionResponse),
            patient.BedAssignments
                .OrderBy(assignment => assignment.Id)
                .Select(ToBedAssignmentResponse));
    }

    private static AdmissionResponseDto ToAdmissionResponse(Admission admission)
    {
        return new AdmissionResponseDto(
            admission.Id,
            admission.AdmissionDate,
            admission.DischargeDate,
            ToWardResponse(admission.Ward));
    }

    private static BedAssignmentDetailsDto ToBedAssignmentResponse(BedAssignment assignment)
    {
        return new BedAssignmentDetailsDto(
            assignment.Id,
            assignment.From,
            assignment.To,
            ToBedResponse(assignment.Bed));
    }

    private static BedResponseDto ToBedResponse(Bed bed)
    {
        return new BedResponseDto(
            bed.Id,
            ToBedTypeResponse(bed.BedType),
            ToRoomResponse(bed.Room));
    }

    private static BedTypeResponseDto ToBedTypeResponse(BedType bedType)
    {
        return new BedTypeResponseDto(bedType.Id, bedType.Name, bedType.Description);
    }

    private static RoomResponseDto ToRoomResponse(Room room)
    {
        return new RoomResponseDto(room.Id, room.HasTv, ToWardResponse(room.Ward));
    }

    private static WardResponseDto ToWardResponse(Ward ward)
    {
        return new WardResponseDto(ward.Id, ward.Name, ward.Description);
    }
}

public record CreateBedAssignmentRequestDto(
    DateTime From,
    DateTime? To,
    string BedType,
    string Ward);

public record PatientResponseDto(
    string Pesel,
    string FirstName,
    string LastName,
    int Age,
    string Sex,
    IEnumerable<AdmissionResponseDto> Admissions,
    IEnumerable<BedAssignmentDetailsDto> BedAssignments);

public record AdmissionResponseDto(
    int Id,
    DateTime AdmissionDate,
    DateTime? DischargeDate,
    WardResponseDto Ward);

public record BedAssignmentDetailsDto(
    int Id,
    DateTime From,
    DateTime? To,
    BedResponseDto Bed);

public record BedAssignmentResponseDto(
    int Id,
    string PatientPesel,
    DateTime From,
    DateTime? To,
    BedResponseDto Bed);

public record BedResponseDto(
    int Id,
    BedTypeResponseDto BedType,
    RoomResponseDto Room);

public record BedTypeResponseDto(
    int Id,
    string Name,
    string Description);

public record RoomResponseDto(
    string Id,
    bool HasTv,
    WardResponseDto Ward);

public record WardResponseDto(
    int Id,
    string Name,
    string Description);
