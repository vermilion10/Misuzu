using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Handlers;

public static class PhotoHandlers
{
    private const string IdolShootName = "アイドル撮影";
    private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    public static void Register(GrpcDispatcher dispatcher, MasterStore master, PhotoStorage storage)
    {
        dispatcher.Map<PhotoCreateIdolRequest>("/client.api.Photo/CreateIdol", (request, tx) =>
        {
            var folder = tx.Single<User>().PublicUserId;
            foreach (var photo in request.Photos)
            {
                foreach (var id in photo.UserPhotoIds)
                {
                    var row = New(tx, folder, id, $"{IdolShootName} {Day(tx.Now)}", tx.Now.ToUnixTimeMilliseconds());
                    row.CharacterIds.AddRange(photo.CharacterSettings.Select(c => c.CharacterId).Distinct());
                    row.PhotoBackgroundId = request.PhotoBackgroundId;
                    tx.Put(row);
                }
            }
            return new PhotoCreateIdolResponse();
        });

        dispatcher.Map<PhotoCreateRequest>("/client.api.Photo/Create", (request, tx) =>
        {
            var folder = tx.Single<User>().PublicUserId;
            var characters = new[] { request.CharacterId }.Concat(request.UnitCharacters.Select(u => u.CharacterId)).Where(c => c.Length > 0).Distinct().ToList();
            foreach (var id in request.UserPhotoIds)
            {
                var row = New(tx, folder, id, $"{Names(master, characters)} {Day(tx.Now)}", tx.Now.ToUnixTimeMilliseconds());
                row.IdolCardId = request.IdolCardId;
                row.CharacterIds.AddRange(characters);
                tx.Put(row);
            }
            return new PhotoCreateResponse();
        });

        dispatcher.Map<PhotoCreateByMemoryRequest>("/client.api.Photo/CreateByMemory", (request, tx) =>
        {
            var memory = tx.Find<UserMemory>(request.UserMemoryId) ?? throw GameErrorException.NotFound($"memory {request.UserMemoryId}");
            var id = Guid.NewGuid().ToString();
            var shot = DateTimeOffset.FromUnixTimeMilliseconds(memory.ShotTime);
            var row = New(tx, tx.Single<User>().PublicUserId, id, $"{Names(master, [memory.CharacterId])} {Day(shot)}", memory.ShotTime);
            row.IdolCardId = memory.IdolCardId;
            row.CharacterIds.Add(memory.CharacterId);
            if (memory.ImagePath.Length > 0)
            {
                storage.Copy(memory.ImagePath, row.ImagePath);
            }
            tx.Put(row);
            return new PhotoCreateByMemoryResponse { UserPhotoId = id };
        });

        dispatcher.Map<PhotoDeleteRequest>("/client.api.Photo/Delete", (request, tx) =>
        {
            foreach (var id in request.UserPhotoIds)
            {
                var row = tx.Find<UserPhoto>(id) ?? throw GameErrorException.NotFound($"photo {id}");
                if (row.IsProtected)
                {
                    throw GameErrorException.Invalid($"photo {id} is protected");
                }
                tx.Delete(row);
            }
            return new PhotoDeleteResponse();
        });

        dispatcher.Map<PhotoUpdateNameRequest>("/client.api.Photo/UpdateName", (request, tx) =>
        {
            var row = tx.Find<UserPhoto>(request.UserPhotoId) ?? throw GameErrorException.NotFound($"photo {request.UserPhotoId}");
            row.Name = request.Name;
            tx.Put(row);
            return new PhotoUpdateNameResponse();
        });

        dispatcher.Map<PhotoUpdateProtectionRequest>("/client.api.Photo/UpdateProtection", (request, tx) =>
        {
            var row = tx.Find<UserPhoto>(request.UserPhotoId) ?? throw GameErrorException.NotFound($"photo {request.UserPhotoId}");
            row.IsProtected = request.IsProtected;
            tx.Put(row);
            return new PhotoUpdateProtectionResponse();
        });

        dispatcher.Map<PhotoReportMissionRequest>("/client.api.Photo/ReportMission", (request, tx) =>
        {
            foreach (var count in request.CharacterCounts.Where(c => c.Count > 0 && c.CharacterId.Length > 0))
            {
                tx.Track(MissionType.IncrementCharacterPhotoCount, count.Count, [count.CharacterId]);
            }
            return new PhotoReportMissionResponse();
        });
    }

    private static UserPhoto New(UserTransaction tx, string folder, string id, string name, long shotTime)
    {
        if (id.Length == 0 || tx.Find<UserPhoto>(id) is not null)
        {
            throw GameErrorException.Invalid($"photo id {id} is empty or already used");
        }
        return new UserPhoto { UserPhotoId = id, ImagePath = PhotoStorage.MemoryPath(folder, id), Name = name, ShotTime = shotTime };
    }

    private static string Day(DateTimeOffset time)
    {
        var local = time.ToOffset(Japan);
        return $"{local.Month}/{local.Day}";
    }

    private static string Names(MasterStore master, IEnumerable<string> characters)
    {
        return string.Join("・", characters.Select(id => master.Find<Master.Character>(id) is { } c ? $"{c.LastName} {c.FirstName}" : id));
    }
}
