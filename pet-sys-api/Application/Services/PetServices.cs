using Application.Interfaces;
using Application.Models;
using Application.Authorization;
using Domain.Common;
using Domain.Entities;
using Domain.Enums;
using Domain.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Threading.Tasks;

namespace Application.Services
{
    public class PetServices : IPetServices
    {
        public readonly IPetRepository _petRepository;
        public readonly IUserRepository _userRepository;
        public readonly IBreedRepository _breedRepository;
        public readonly IAzureBlobStorage _azureBlobStorage;
        private readonly ICurrentUser _currentUser;

        public PetServices(IPetRepository petRepository, IUserRepository userRepository, IBreedRepository breedRepository, IAzureBlobStorage azureBlobStorage, ICurrentUser currentUser)
        {
            _petRepository = petRepository;
            _userRepository = userRepository;
            _azureBlobStorage = azureBlobStorage;
            _breedRepository = breedRepository;
            _currentUser = currentUser;
        }

        public async Task<PetDetailDTO> GetPetByIdAsync(int id)
        {
            var callerId = _currentUser.Id;
            var callerRole = _currentUser.Role;

            if (!callerId.HasValue || !callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }
            var pet = await _petRepository.GetByIdAsync(id);
            if (pet == null || !AccessRules.CanReadPet(callerId.Value, callerRole.Value, pet.ClientId))
            {
                throw new KeyNotFoundException($"Pet with id {id} was not found.");
            }
            var imageUrls = await GetPetImageUrlsAsync(new[] { pet });

            return new PetDetailDTO
            {
                Id = pet.Id,
                Name = pet.Name,
                SpeciesId = pet.Breed.SpeciesId,
                SpeciesName = pet.Breed.Species.Name,
                BreedId = pet.BreedId,
                BreedName = pet.Breed.Name,
                BirthDate = pet.BirthDate,
                ClientId = pet.ClientId,
                ClientName = pet.Client.User.FullName,
                IsSuspended = pet.IsSuspended,
                ImageUrl = imageUrls.TryGetValue(pet.Id, out var imageUrl) ? imageUrl : null
            };
        }

        public async Task<PetDTO> AddPetAsync(CreateEditPetDTO dto)
        {
            var callerRole = _currentUser.Role;

            if (!callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }

            if (!AccessRules.IsStaff(callerRole.Value))
            {
                throw new UnauthorizedAccessException("Only staff can perform this operation.");
            }
            User? client = await _userRepository.GetByIdAsync(dto.ClientId);

            if (client == null || client.Role != UserRole.Client)
            {
                throw new ArgumentException("ClientId does not reference an existing client.");
            }

            if (client.IsSuspended)
            {
                throw new ArgumentException($"Client with id {dto.ClientId} is suspended.");
            }

            if (client.ClientProfile == null)
            {
                throw new ArgumentException($"Client with id {dto.ClientId} does not have a client profile.");
            }

            var breed = await GetBreedAsync(dto.BreedId);

            var pet = new Pet
            {
                Name = dto.Name,
                BreedId = dto.BreedId,
                BirthDate = dto.BirthDate.Value,
                ClientId = dto.ClientId
            };

            var created = await _petRepository.AddAsync(pet);
            return new PetDTO
            {
                Id = created.Id,
                Name = created.Name,
                SpeciesId = breed.SpeciesId,
                SpeciesName = breed.Species.Name,
                BreedId = created.BreedId,
                BreedName = breed.Name,
                BirthDate = created.BirthDate,
                ClientId = created.ClientId,
                IsSuspended = created.IsSuspended,
                ImageUrl = null
            };
        }

        public async Task<PetDTO> UpdatePetAsync(int id, CreateEditPetDTO dto)
        {
            var callerRole = _currentUser.Role;

            if (!callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }

            if (!AccessRules.IsStaff(callerRole.Value))
            {
                throw new UnauthorizedAccessException("Only staff can perform this operation.");
            }
            Pet? existing = await _petRepository.GetByIdAsync(id);
            if (existing == null)
            {
                throw new KeyNotFoundException($"Pet with id {id} was not found.");
            }

            if (existing.IsSuspended)
            {
                throw new ArgumentException($"Pet with id {id} is suspended.");
            }

            User? client = await _userRepository.GetByIdAsync(dto.ClientId);

            if (client == null || client.Role != UserRole.Client)
            {
                throw new ArgumentException("ClientId does not reference an existing client.");
            }

            if (client.IsSuspended)
            {
                throw new ArgumentException($"Client with id {dto.ClientId} is suspended.");
            }

            if (client.ClientProfile == null)
            {
                throw new ArgumentException($"Client with id {dto.ClientId} does not have a client profile.");
            }

            var breed = await GetBreedAsync(dto.BreedId);

            existing.Name = dto.Name;
            existing.BreedId = dto.BreedId;
            existing.BirthDate = dto.BirthDate.Value;
            existing.ClientId = dto.ClientId;

            await _petRepository.UpdateAsync(id, existing);

            return new PetDTO
            {
                Id = existing.Id,
                Name = existing.Name,
                SpeciesId = breed.SpeciesId,
                SpeciesName = breed.Species.Name,
                BreedId = existing.BreedId,
                BreedName = breed.Name,
                BirthDate = existing.BirthDate,
                ClientId = existing.ClientId,
                IsSuspended = existing.IsSuspended
            };
        }

        public async Task<IEnumerable<PetDTO>> GetPetsByClientAsync(int clientId)
        {
            var callerId = _currentUser.Id;
            var callerRole = _currentUser.Role;

            if (!callerId.HasValue || !callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }

            if (!AccessRules.CanReadPet(callerId.Value, callerRole.Value, clientId))
            {
                throw new UnauthorizedAccessException("You cannot access another client's pets.");
            }

            var pets = await _petRepository.GetByClientIdAsync(clientId);
            var imageUrls = await GetPetImageUrlsAsync(pets);

            return pets.Select(pet => new PetDTO
            {
                Id = pet.Id,
                Name = pet.Name,
                SpeciesId = pet.Breed.SpeciesId,
                SpeciesName = pet.Breed.Species.Name,
                BreedId = pet.BreedId,
                BreedName = pet.Breed.Name,
                BirthDate = pet.BirthDate,
                ClientId = pet.ClientId,
                ClientName = pet.Client.User.FullName,
                IsSuspended = pet.IsSuspended,
                ImageUrl = imageUrls.TryGetValue(pet.Id, out var imageUrl)
                    ? imageUrl
                    : null
            });
        }
        public async Task SuspendPetAsync(int id)
        {
            await SetSuspendedAsync(id, true);
        }

        public async Task ReactivatePetAsync(int id)
        {
            await SetSuspendedAsync(id, false);
        }

        private async Task SetSuspendedAsync(int id, bool isSuspended)
        {
            var callerRole = _currentUser.Role;

            if (!callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }

            if (!AccessRules.IsStaff(callerRole.Value))
            {
                throw new UnauthorizedAccessException("Only staff can perform this operation.");
            }
            Pet? existing = await _petRepository.GetByIdAsync(id);

            if (existing == null)
            {
                throw new KeyNotFoundException($"Pet with id {id} was not found.");
            }

            if (!isSuspended)
            {
                User? client =await _userRepository.GetByIdAsync(existing.ClientId);

                if (client == null || client.Role != UserRole.Client || client.ClientProfile == null)
                {
                    throw new ArgumentException("The pet does not have a valid client.");
                }

                if (client.IsSuspended)
                {
                    throw new ArgumentException("A pet cannot be reactivated while its owner is suspended.");
                }
            }

            existing.IsSuspended = isSuspended;
            existing.SuspendedWithOwner = false;

            await _petRepository.UpdateAsync(id, existing);
        }

        public async Task<PaginatedList<PetDTO>> GetPetsPagedAsync(PetQuery q)
        {
            var callerRole = _currentUser.Role;

            if (!callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }

            if (!AccessRules.IsStaff(callerRole.Value))
            {
                throw new UnauthorizedAccessException("Only staff can perform this operation.");
            }
            if (q.PageIndex < 1 || q.PageSize < 1)
            {
                throw new ArgumentException("Page index and page size must be greater than 0.");
            }

            if (q.PageSize > 50)
            {
                throw new ArgumentException("Page size cannot be greater than 50.");
            }

            var page = await _petRepository.GetPagedAsync(q);
            var imageUrls = await GetPetImageUrlsAsync(page.Items);

            var items = page.Items.Select(pet => new PetDTO
            {
                Id = pet.Id,
                Name = pet.Name,
                SpeciesId = pet.Breed.SpeciesId,
                SpeciesName = pet.Breed.Species.Name,
                BreedId = pet.BreedId,
                BreedName = pet.Breed.Name,
                BirthDate = pet.BirthDate,
                ClientId = pet.ClientId,
                ClientName = pet.Client.User.FullName,
                IsSuspended = pet.IsSuspended,
                ImageUrl = imageUrls.TryGetValue(pet.Id, out var imageUrl)
                    ? imageUrl
                    : null
            }).ToList();

            return new PaginatedList<PetDTO>(items, page.PageIndex, page.TotalPages);
        }

        private async Task<IReadOnlyDictionary<int, Uri>> GetPetImageUrlsAsync(IEnumerable<Pet> pets)
        {
            var petsWithImages = pets
                .Where(pet => !string.IsNullOrWhiteSpace(pet.BlobImage))
                .ToArray();

            if (petsWithImages.Length == 0)
            {
                return new Dictionary<int, Uri>();
            }

            var urlsByBlobName = await _azureBlobStorage.GetReadUrlsAsync(
                petsWithImages.Select(pet => pet.BlobImage!).Distinct());

            return petsWithImages
                .Where(pet => urlsByBlobName.ContainsKey(pet.BlobImage!))
                .ToDictionary(pet => pet.Id, pet => urlsByBlobName[pet.BlobImage!]);
        }

        private async Task<Breed> GetBreedAsync(int breedId)
        {
            var breed = await _breedRepository.GetByIdAsync(breedId);
            if (breed == null)
            {
                throw new ArgumentException("BreedId does not reference an existing breed.");
            }

            return breed;
        }

        public async Task UploadImageAsync(int petId, Stream imageStream, string contentType, CancellationToken cancellationToken = default)
        {
            var callerRole = _currentUser.Role;

            if (!callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }

            if (!AccessRules.IsStaff(callerRole.Value))
            {
                throw new UnauthorizedAccessException("Only staff can perform this operation.");
            }
            var existing = await _petRepository.GetByIdAsync(petId);
            if (existing == null)
            {
                throw new KeyNotFoundException($"Pet with id {petId} was not found.");
            }

            if (existing.IsSuspended)
            {
                throw new ArgumentException($"Pet with id {petId} belongs to a suspended client.");
            }

            var blobImage = await _azureBlobStorage.UploadImageAsync(imageStream, contentType, cancellationToken);

            existing.BlobImage = blobImage;

            var updated = await _petRepository.UpdateAsync(petId, existing);
            if (updated == null)
            {
                throw new KeyNotFoundException($"Pet with id {petId} was not found.");
            }
        }

        public async Task DeleteImageAsync(int petId, CancellationToken cancellationToken = default)
        {
            var callerRole = _currentUser.Role;

            if (!callerRole.HasValue)
            {
                throw new UnauthorizedAccessException("A valid current user is required.");
            }

            if (!AccessRules.IsStaff(callerRole.Value))
            {
                throw new UnauthorizedAccessException("Only staff can perform this operation.");
            }
            var existing = await _petRepository.GetByIdAsync(petId);
            if (existing == null)
            {
                throw new KeyNotFoundException($"Pet with id {petId} was not found.");
            }

            if (existing.IsSuspended)
            {
                throw new ArgumentException($"Pet with id {petId} belongs to a suspended client.");
            }

            var blobImage = existing.BlobImage;
            if (string.IsNullOrWhiteSpace(blobImage))
            {
                return;
            }

            await _azureBlobStorage.DeleteBlobAsync(blobImage, cancellationToken);

            existing.BlobImage = null;

            var updated = await _petRepository.UpdateAsync(petId, existing);
            if (updated == null)
            {
                throw new KeyNotFoundException($"Pet with id {petId} was not found.");
            }
        }

    }
}
