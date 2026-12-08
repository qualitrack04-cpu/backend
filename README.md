# QualiTrack Backend

Backend API untuk sistem **QualiTrack** — aplikasi manajemen audit internal, temuan (finding), dan tindakan perbaikan (CAPA) berbasis standar ISO 9001 & ISO 14001.

> Dokumen ini adalah acuan teknis backend: arsitektur, konfigurasi, daftar endpoint, database,
> testing, dan deployment. Perubahan yang berdampak ke klien Web & Mobile dicatat terpisah di
> [`docs/CHANGELOG.md`](../docs/CHANGELOG.md).

---

## Daftar Isi

| # | Bagian |
|---|---|
| 1 | [Tech Stack](#1-tech-stack) |
| 2 | [Kebutuhan & Cara Menjalankan](#2-kebutuhan--cara-menjalankan) |
| 3 | [Environment Variables](#3-environment-variables) |
| 4 | [Konfigurasi Storage (Local / S3)](#4-konfigurasi-storage-local--s3) |
| 5 | [Arsitektur & Alur Request](#5-arsitektur--alur-request) |
| 6 | [Struktur Project](#6-struktur-project) |
| 7 | [API Endpoints](#7-api-endpoints) |
| 8 | [Pagination, Filtering & Sorting](#8-pagination-filtering--sorting) |
| 9 | [Format Tanggal pada Response](#9-format-tanggal-pada-response) |
| 10 | [Autentikasi & Keamanan](#10-autentikasi--keamanan) |
| 11 | [Role & Status User](#11-role--status-user) |
| 12 | [Database, Migration & Seeder](#12-database-migration--seeder) |
| 13 | [Upload File & Evidence](#13-upload-file--evidence) |
| 14 | [Caching & Performa](#14-caching--performa) |
| 15 | [Testing](#15-testing) |
| 16 | [Deployment](#16-deployment) |
| 17 | [Troubleshooting](#17-troubleshooting) |
| 18 | [Catatan Teknis / Known Issues](#18-catatan-teknis--known-issues) |

---

## 1. Tech Stack

| Komponen | Teknologi | Keterangan |
|---|---|---|
| Framework | ASP.NET Core **10** (`net10.0`) | Web API berbasis controller |
| ORM | EF Core 10 + `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.1 | `AddDbContextPool` (pool **32**), `CommandTimeout(30)` |
| Database | PostgreSQL **16** | `jsonb` untuk `SpcAnalysis.DataPoints` |
| Auth | JWT Bearer (`Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.7) | HMAC-SHA + key simetris |
| Password & OTP | `BCrypt.Net-Next` 4.1.0 | Hash password dan hash OTP |
| Email | MailKit 4.16.0 | SMTP Gmail (kirim OTP) |
| PDF | QuestPDF 2026.5.0 + SkiaSharp 3.119.2 | Laporan audit |
| Excel | ExcelDataReader 3.9.0 | Import data SPC (`.xls` / `.xlsx`) |
| Storage | Local filesystem / S3 (AWSSDK.S3, kompatibel MinIO) | Lihat [bagian 4](#4-konfigurasi-storage-local--s3) |
| Dokumentasi API | Swashbuckle 10.1.7 (Swagger) | Aktif hanya saat `Development` |
| Env file | DotNetEnv 3.2.0 | Memuat `.env` saat runtime |
| Testing | xUnit 2.9.3 + `Microsoft.AspNetCore.Mvc.Testing` 10.0.7 | Integration test dengan PostgreSQL nyata |
| Deployment | Docker multi-stage + Docker Compose | Container listen di port `5144` |

SDK yang dipakai saat pengembangan: **.NET SDK 10.0.x** (terakhir diverifikasi `10.0.302`).

---

## 2. Kebutuhan & Cara Menjalankan

**Prasyarat**

- .NET SDK 10.0.x — cek dengan `dotnet --version`
- PostgreSQL 16 (lokal atau container)
- Docker + Docker Compose (opsional, untuk mode container)
- Bash + Docker (khusus `run-integration-tests.sh`, dijalankan di Linux/WSL/CI)

### 2.1 Lokal tanpa Docker

```bash
git clone https://github.com/pens-pbl/QualiTrack-backend.git
cd QualiTrack-backend

# 1. Siapkan .env (JWT_SECRET minimal 32 karakter)
# 2. Sesuaikan connection string "Supabase" di appsettings.json

dotnet restore
dotnet run
```

`Program.cs` menjalankan **migrasi otomatis** saat startup (`db.Database.MigrateAsync()`)
lalu `DbSeeder.SeedAsync(db)`, sehingga `dotnet ef database update` **tidak wajib**.
Jika ingin manual: `dotnet ef database update`.

Saat environment `Development`, Swagger UI tersedia di `http://localhost:5146/swagger`
(profil `http` pada `Properties/launchSettings.json`; profil `https` juga membuka
`https://localhost:7249`). Port `5144` hanya dipakai container Docker.

> ⚠️ Environment `Test` menonaktifkan `DotNetEnv`, migrasi otomatis, seeder, dan static
> file `uploads`, karena test memakai database dan storage terisolasi sendiri.

### 2.2 Lokal dengan Docker

```bash
echo "JWT_SECRET=your-secret-key-minimal-32-chars" > .env
docker compose up -d --build      # db + minio + api
docker compose ps
```

Development environment terpisah (PostgreSQL sendiri, tanpa MinIO):

```bash
docker compose -f docker-compose.dev.yml up -d --build
```

### 2.3 API di host + PostgreSQL dari Compose

Jika `dotnet run` gagal dengan PostgreSQL `28P01`, cocokkan kredensial di `.env` atau
`ConnectionStrings__Supabase` dengan akun database yang sedang berjalan. PostgreSQL di
Docker memakai volume persisten — mengganti `POSTGRES_PASSWORD` di Compose saja **tidak**
mengganti sandi akun yang sudah ada di volume.

Untuk menjalankan API di host sambil memakai PostgreSQL Compose, buka port database hanya
di localhost dengan override lokal:

```bash
docker compose -f docker-compose.yml -f docker-compose.local.yml up -d db
```

Port `5434` **bukan** default repo ini: profil lokal di `Properties/launchSettings.json`
menyetel `POSTGRES_PORT=5432`, jadi sesuaikan bila PostgreSQL host berjalan di port lain.
`POSTGRES_HOST` tersedia bila database host berbeda dari `localhost`. Untuk override Compose
(`docker-compose.local.yml`), file tersebut **belum tersedia** di repo — lihat
[bagian 18](#18-catatan-teknis--known-issues). Perintah Compose juga dapat me-recreate container
database yang sedang berjalan; pastikan waktu restart sesuai sebelum menjalankannya.

### 2.4 Server production

```bash
ssh d4@10.154.0.116
cd ~/apps/QualiTrack-backend
git pull origin main
docker compose down
docker compose up -d --build
```

Base URL produksi: `https://be.qualitrack.labs.it.pens.ac.id`
(frontend memakai `VITE_API_BASE_URL_PRIORITAS=https://api.qualitrack.my.id/api`).

---

## 3. Environment Variables

`Program.cs` memuat `.env` via `DotNetEnv` (`Env.Load()` + `Env.TraversePath().Load()`),
lalu **menimpa** sebagian konfigurasi dengan environment variable proses.

| Variable | Wajib | Fungsi |
|---|---|---|
| `JWT_SECRET` | ✅ | Menimpa `Jwt:Key` (minimal 32 karakter) |
| `OAUTH_PW` | ✅ (fitur OTP) | Menimpa `Email:Password` (App Password Gmail) |
| `POSTGRES_DB` | ⭕ | Menimpa `Database` pada connection string |
| `POSTGRES_USER` | ⭕ | Menimpa `Username` |
| `POSTGRES_PASSWORD` | ⭕ | Menimpa `Password` |
| `POSTGRES_HOST` | ⭕ | Menimpa `Host` |
| `POSTGRES_PORT` | ⭕ | Menimpa `Port` (divalidasi 1–65535) |
| `Storage__UseS3` | ⭕ | `"true"` → `S3StorageService`, selain itu `LocalStorageService` |
| `RAILWAY_ENVIRONMENT` | ⭕ | Jika ada, storage **dipaksa** memakai S3 |
| `S3__Endpoint` / `AWS_ENDPOINT_URL` | ⭕ (mode S3) | Endpoint S3 / MinIO |
| `S3__BucketName` / `AWS_S3_BUCKET_NAME` | ⭕ (mode S3) | Nama bucket |
| `S3__AccessKeyId` / `AWS_ACCESS_KEY_ID` | ⭕ (mode S3) | Access key |
| `S3__SecretAccessKey` / `AWS_SECRET_ACCESS_KEY` | ⭕ (mode S3) | Secret key |
| `ASPNETCORE_ENVIRONMENT` | ⭕ | `Development` → Swagger aktif; `Test` → mode test |
| `ASPNETCORE_URLS` | ⭕ | URL listen Kestrel (Docker: `http://+:5144`) |

`POSTGRES_*` hanya dipakai jika `POSTGRES_DB`, `POSTGRES_USER`, dan `POSTGRES_PASSWORD`
**ketiganya** terisi.

**Nilai non-secret di `appsettings.json`**

| Key | Nilai default | Catatan |
|---|---|---|
| `ConnectionStrings:Supabase` | `Host=localhost;Database=qualitrack;Username=postgres;Password=postgres` | Nama key historis (bukan Supabase) |
| `Jwt:Issuer` / `Jwt:Audience` | `QualiTrack` | Harus sama saat validasi token |
| `Jwt:Key` | `${JWT_SECRET}` | Placeholder, nilai efektif dari environment |
| `Email:From` | `qualitrack04@gmail.com` | Pengirim OTP |
| `Email:Host` / `Email:Port` | `smtp.gmail.com` / `587` | STARTTLS |
| `Logging:LogLevel:Default` | `Information` | `Microsoft.AspNetCore` = `Warning` |
| `AllowedHosts` | `*` | — |

> ℹ️ Sintaks `${JWT_SECRET}` di `appsettings.json` **tidak** di-expand otomatis oleh
> ASP.NET Core. Nilai efektif selalu berasal dari environment variable `JWT_SECRET`
> (lihat override di `Program.cs`) atau provider konfigurasi lain seperti `Jwt__Key`
> dan `ConnectionStrings__Supabase`.

---

## 4. Konfigurasi Storage (Local / S3)

Pemilihan implementasi `IStorageService` dilakukan di `Program.cs`:

```
RAILWAY_ENVIRONMENT ada   → S3StorageService
Storage:UseS3 == "true"   → S3StorageService
selain itu                → LocalStorageService
```

| Mode | Perilaku |
|---|---|
| `LocalStorageService` | File disimpan di `{ContentRoot}/uploads` dan disajikan statis pada `/uploads/**`; `GetPresignedUrl` mengembalikan path lokal |
| `S3StorageService` | Objek disimpan dengan key `uploads/{guid}_{namafile}`; `GetPresignedUrl` membuat presigned URL (default 24 jam, maksimal 7 hari karena batas AWS) |

- `PdfController` memakai `IStorageService`, sehingga pada mode local PDF tersimpan di `uploads/`.
- `docker-compose.yml` menyiapkan container MinIO (`9000`/`9001`) tetapi **tidak** menyalakan
  `Storage__UseS3`, sehingga container API tetap memakai storage lokal (volume `uploads_data`)
  kecuali variabel tersebut ditambahkan.
- Ukuran request body dibatasi **10 MB** (`Kestrel: MaxRequestBodySize`).

---

## 5. Arsitektur & Alur Request

Akses data dilakukan **langsung lewat `AppDbContext`** di controller — tidak ada lapisan
repository/unit-of-work. Logika lintas fitur dipisah ke `Services/`, helper murni ke `Helpers/`,
dan konstanta ke `Constants/`.

Urutan pipeline aktual (`Program.cs`):

```
Request
  → UseStaticFiles(/uploads)        // hanya jika bukan environment Test
  → UseStaticFiles()
  → UseResponseCompression()        // gzip level Fastest, aktif juga untuk HTTPS
  → UseCors("AllowFrontend")
  → Stopwatch middleware            // log [PERF] ... ; [SLOW] bila > 500 ms
  → UseAuthentication()             // JWT Bearer
  → UseRateLimiter()                // policy "otp"
  → UseAuthorization()
  → MapControllers()                // global filter: ValidateUserFilter
```

Hal yang berjalan otomatis:

1. **Startup** (selain `Test`): migrasi EF Core lalu `DbSeeder.SeedAsync` (lihat bagian 12).
2. **`ValidateUserFilter`** (global action filter) — setiap request terautentikasi memerlukan
   user dengan `Status = Active` **dan** `EmailVerified = true`. Hasil pengecekan di-cache
   `IMemoryCache` selama 5 menit (key `user_status_{userId}`). Jika gagal →
   `401 { "message": "Akun tidak aktif atau tidak ditemukan" }`.
3. **`ValidateModelAttribute`** — dipasang per controller pada `AuthController`,
   `AdminController`, `AuditPlanController`, `AuditResponseController`,
   `AuditSessionController`, `CapaController`, dan `FindingController`; menghasilkan `400`
   dengan bentuk `{ message, errors, timestamp }`.
4. **Serialisasi JSON** — enum dikirim sebagai **string** (`JsonStringEnumConverter`) dan
   siklus referensi diabaikan (`ReferenceHandler.IgnoreCycles`).
5. **CORS** — hanya `http://localhost:5173`, `https://qualitrack.my.id`, dan
   `https://www.qualitrack.my.id`; header pagination di-*expose* (`X-Total-Count`,
   `X-Total-Pages`, `X-Current-Page`, `X-Page-Size`).
6. **Cache** — `AddMemoryCache()` dipakai dashboard, admin dashboard, quality score, dan
   `ValidateUserFilter` (lihat bagian 14).

> ℹ️ `Middlewares/GlobalExceptionMiddleware.cs` tersedia di repo tetapi **belum didaftarkan**
> pada pipeline (`UseMiddleware<GlobalExceptionMiddleware>()` tidak dipanggil), sehingga
> exception yang tidak tertangani saat ini memakai respons default ASP.NET Core. Detail di
> [bagian 18](#18-catatan-teknis--known-issues).

---

## 6. Struktur Project

```
QualiTrack-backend/
├── Controllers/            # 19 controller API (root) + 4 controller system config
│   └── SystemConfigs/      # TimeZoneConfig, DateFormat, FindingCategory, CapaStatus
├── Models/                 # 21 entity + enum + konstanta UserRoles/UserStatuses
├── DTOs/                   # request/response contract
│   └── SystemConfigs/      # DTO khusus system configuration
├── Data/                   # AppDbContext + DbSeeder
├── Services/               # email, PDF, storage (local/S3), KPI, quality score, dsb.
├── Helpers/                # DateHelper, PaginationHelper, CacheKeys, CacheInvalidator
├── Filters/                # ValidateUserFilter (global), ValidateModelAttribute
├── Middlewares/            # GlobalExceptionMiddleware (belum terdaftar di pipeline)
├── Constants/              # FileConstants, IndonesianTimeZones, SystemConfigKeys, UserStatus
├── Migrations/             # 48 migration EF Core
├── uploads/                # storage lokal (evidence, profiles, PDF)
├── QualiTrack.Tests/       # integration test xUnit + Fixtures
├── .github/workflows/      # CI: restore, build, test, verifikasi publish
├── Dockerfile
├── docker-compose.yml
├── docker-compose.dev.yml
├── run-integration-tests.sh
├── appsettings.json
└── Program.cs              # konfigurasi DI, auth, pipeline
```

### 6.1 Daftar Controller

| Controller | File | Route dasar |
|---|---|---|
| `AuthController` | `Controllers/AuthController.cs` | `api/auth` |
| `UserController` | `Controllers/UserController.cs` | `api/users` |
| `ProfileController` | `Controllers/ProfileController.cs` | `api/profile` |
| `AdminController` | `Controllers/AdminControllers.cs` | `api/admin` |
| `AdminDashboardController` | `Controllers/AdminDashboardController.cs` | `api/admin` |
| `AuditPlanController` | `Controllers/AuditPlanController.cs` | `api/audit-plans` |
| `AuditSessionController` | `Controllers/AuditSessionController.cs` | `api/audit-sessions` |
| `AuditResponseController` | `Controllers/AuditResponseController.cs` | `api/audit-responses` |
| `AuditReportController` | `Controllers/AuditReportController.cs` | `api/audit-reports` |
| `FindingController` | `Controllers/FindingController.cs` | `api/findings` |
| `CapaController` | `Controllers/CapaController.cs` | `api/capas` |
| `ChecklistController` | `Controllers/ChecklistController.cs` | `api/checklists` |
| `DashboardController` | `Controllers/DashboardController.cs` | `api/dashboard` |
| `QualityScoreController` | `Controllers/QualityScoreController.cs` | `api/quality-scores` |
| `SpcController` | `Controllers/SpcController.cs` | `api/spc` |
| `UploadController` | `Controllers/UploadController.cs` | `api/uploads` |
| `DepartmentController` | `Controllers/DepartmentController.cs` | `api/departments` |
| `PdfController` | `Controllers/PdfController.cs` | `api/pdf` |
| `TimeZoneConfigController` | `Controllers/SystemConfigs/TimeZoneConfigController.cs` | `api/system-config/timezone` |
| `DateFormatController` | `Controllers/SystemConfigs/DateFormatController.cs` | `api/system-config/date-format` |
| `FindingCategoryController` | `Controllers/SystemConfigs/FindingCategoryController.cs` | `api/system-config/finding-categories` |
| `CapaStatusController` | `Controllers/SystemConfigs/CapaStatusController.cs` | `api/system-config/capa-statuses` |
| `HealthController` | `Controllers/HealthController.cs` | `api/health` |

### 6.2 Service & helper

| Service / Helper | Fungsi |
|---|---|
| `EmailService` | Kirim OTP registrasi & reset via SMTP MailKit |
| `PdfReportService` | Menyusun laporan audit dengan QuestPDF |
| `IStorageService` → `LocalStorageService` / `S3StorageService` | Simpan, ambil URL, hapus file evidence & PDF |
| `FileValidationService` | Validasi ukuran, ekstensi, dan magic bytes file upload |
| `QualityScoreService` | Perhitungan trend compliance per bulan/departemen |
| `KpiService` | KPI pada profil user |
| `RecentActivityService` | Aktivitas terbaru pada profil |
| `AdminActivityService` | Audit trail aksi admin (`AdminActivityLog`) |
| `ConfigService` | Baca `TimeZone` & `DateFormat` dari `SystemConfigs` (cache 5 menit per instance) |
| `DateHelper` | Format tanggal WIB `dd MMMM yyyy` / `dd MMMM yyyy, HH:mm` |
| `PaginationHelper` | `ToPagedResultAsync` + `SetPaginationHeaders` |
| `CacheKeys` / `CacheInvalidator` | Key cache dashboard & invalidasi setelah perubahan data |

---

## 7. API Endpoints

- **Base URL produksi:** `https://be.qualitrack.labs.it.pens.ac.id`
- **Auth header:** `Authorization: Bearer {token}`
- Semua route berawalan `/api` dan memakai **kebab-case** (`api/audit-plans`, `api/capas`, dst.).
- **Akses:** `Publik` = tanpa token, `Login` = semua role terautentikasi, selain itu daftar
  role yang diizinkan (`QM` = `QualityManager`).
- Total **119 endpoint** pada **23 controller**.

### 7.1 Konvensi umum response

| Situasi | Bentuk response |
|---|---|
| Sukses (mayoritas) | `{ "data": ... }` atau `{ "message": "...", "data": ... }`; sebagian endpoint mengembalikan array/objek langsung |
| Validasi DTO gagal | `400 { "message": "Validasi gagal. Periksa kembali data yang Anda kirim.", "errors": { "field": ["..."] }, "timestamp": "..." }` |
| Aturan bisnis gagal | `400 { "message": "..." }` |
| Tidak ditemukan | `404 { "message": "..." }` |
| Token tidak ada / tidak valid | `401` |
| Role tidak sesuai atau bukan pemilik data | `403` |
| Rate limit OTP terlampaui | `429` |

Contoh respons error yang sering dipakai:

```json
{
  "message": "Status tidak valid. Gunakan Open, InProgress, atau Closed."
}
```

### 7.2 Matriks akses per role

| Modul | Admin | QualityManager | AuditorInternal | Auditee |
|---|:--:|:--:|:--:|:--:|
| `api/auth` — register, verify, login, forgot-password | Publik | Publik | Publik | Publik |
| `api/auth` — whoami, change-password, ganti email | ✅ | ✅ | ✅ | ✅ |
| `api/users` (list, auditors) | ✅ | ✅ | ❌ | ❌ |
| `api/users/pic-candidates` | ✅ | ✅ | ✅ | ❌ |
| `api/profile` | ✅ | ✅ | ✅ | ✅ |
| `api/admin` — users & dashboard | ✅ | ❌ | ❌ | ❌ |
| `api/admin` — iso-standards / spc-units (GET) | ✅ | ✅ | ✅ | ✅ |
| `api/admin` — iso-standards / spc-units (tulis) | ✅ | ❌ | ❌ | ❌ |
| `api/audit-plans` (GET) | ✅ | ✅ | ✅ | ✅ |
| `api/audit-plans` (POST/PUT/DELETE) | ✅ | ✅ | ❌ | ❌ |
| `api/audit-sessions` (buat, complete) | ✅ | ✅ | ✅ | ❌ |
| `api/audit-sessions` (cancel) | ✅ | ✅ | ❌ | ❌ |
| `api/audit-sessions` GET & summary | ✅ | ✅ | ✅ | ✅ |
| `api/audit-responses` (batch, progress) | ✅ | ✅ | ✅ | ❌ |
| `api/audit-responses/by-session` | ✅ | ✅ | ✅ | ✅ |
| `api/findings` (GET, POST, PUT) | ✅ | ✅ | ✅ | ✅ |
| `api/findings` (PATCH status) | ✅ | ✅ | ❌ | ❌ |
| `api/findings` (DELETE) | ✅ | ❌ | ❌ | ❌ |
| `api/capas` (GET, PATCH status) | ✅ | ✅ | ✅ | ✅ |
| `api/capas` (create, update, actions) | ❌ | ✅ | ✅ | ❌ |
| `api/capas` (closeout) | ✅ | ✅ | ✅ | ❌ |
| `api/capas` (DELETE) | ✅ | ✅ | ❌ | ❌ |
| `api/checklists` (GET + items) | ✅ | ✅ | ✅ | ❌ |
| `api/checklists` (POST/PUT/DELETE) | ✅ | ❌ | ❌ | ❌ |
| `api/dashboard`, `api/quality-scores` | ✅ | ✅ | ✅ | ✅ |
| `api/spc`, `api/audit-reports`, `api/pdf` | ✅ | ✅ | ✅ | ✅ |
| `api/uploads` | ✅ | ✅ | ✅ | ✅ (hapus terbatas pada data miliknya) |
| `api/departments` (GET) | ✅ | ✅ | ✅ | ✅ |
| `api/departments` (tulis, logo) | ✅ | ❌ | ❌ | ❌ |
| `api/system-config/*` (GET) | ✅ | ✅ | ✅ | ✅ |
| `api/system-config/*` (tulis) | ✅ | ❌ | ❌ | ❌ |
| `api/health` | Publik | Publik | Publik | Publik |

Catatan role:

- Nilai `Auditor` diterima sebagai **alias** dan dinormalisasi menjadi `AuditorInternal`
  (`UserRoles.NormalizeRole`) saat register maupun saat JWT dibuat.
- `api/quality-scores` masih mencantumkan role `Auditor` pada atribut otorisasi; claim yang
  dikirim selalu `AuditorInternal`, sehingga akses tetap berjalan.
- `DELETE api/uploads/{fileId}` dijaga di level kode: `Admin`/`QM` selalu boleh, sedangkan
  role lain hanya bila ia reporter finding, auditor sesi, atau PIC CAPA terkait.

### 7.3 🔐 Auth — `/api/auth`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| POST | `/register` | Registrasi user baru + kirim OTP ke email | Publik |
| POST | `/verify-email` | Verifikasi OTP → status user menjadi `Active` | Publik (rate limit) |
| POST | `/resend-otp` | Kirim ulang OTP registrasi | Publik (rate limit) |
| POST | `/login` | Login → `{ token, role, fullName }` | Publik |
| GET | `/whoami` | Identitas & seluruh claim user login | Login |
| POST | `/logout` | Logout (token dihapus di sisi klien) | Publik |
| POST | `/change-password` | Ganti password (tanpa password lama) | Login |
| POST | `/forgot-password/request-otp` | Kirim OTP reset password | Publik (rate limit) |
| POST | `/forgot-password/verify-otp` | Verifikasi OTP → `resetToken` (berlaku 10 menit) | Publik (rate limit) |
| POST | `/forgot-password/reset` | Reset password dengan `resetToken` | Publik |
| POST | `/request-email-change-otp` | Minta OTP untuk email baru (`PendingEmail`) | Login (rate limit) |
| POST | `/verify-email-change` | Verifikasi OTP → email diganti | Login (rate limit) |

`POST /register` menerima `{ fullName, email, password, role }`. Role yang boleh didaftarkan
mandiri: `QualityManager`, `AuditorInternal`, `Auditee`. Role `Admin` ditolak, dan mengirim
ulang email yang belum terverifikasi akan memperbarui data + mengirim OTP baru.

Aturan password:

| Alur | Aturan |
|---|---|
| Register & reset password | Minimal **6** karakter, harus sama dengan konfirmasi |
| Change password | Minimal **8** karakter, kombinasi huruf besar & kecil, angka, karakter spesial; tidak boleh sama dengan password lama |

---

### 7.4 👤 User — `/api/users`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | List user; query `role`, `pageNumber`, `pageSize` | Admin, QM |
| GET | `/auditors` | List user dengan role auditor | Admin, QM |
| GET | `/pic-candidates` | Kandidat PIC untuk CAPA | Admin, QM, AuditorInternal |

---

### 7.5 🙋 Profile — `/api/profile`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | Profil user yang sedang login | Login |
| PUT | `/` | Update nama lengkap | Login |
| GET | `/kpi` | KPI user (audit, finding, CAPA) | Login |
| GET | `/recent-activity` | Aktivitas terbaru; query `limit` (default 10), `pageNumber`, `pageSize` | Login |
| POST | `/photo` | Upload foto profil (multipart form, field `file`) | Login |
| DELETE | `/photo` | Hapus foto profil | Login |

> `recent-activity` tetap memakai batas bawaan `limit=10` ketika pagination tidak diminta.

---

### 7.6 🛠️ Admin — `/api/admin`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/users` | List user; query `search`, `role`, `status`, `pageNumber`, `pageSize` | Admin |
| GET | `/users/{id}` | Detail user | Admin |
| PUT | `/users/{id}` | Update data user | Admin |
| PATCH | `/users/{id}/role` | Ubah role user | Admin |
| PATCH | `/users/{id}/status` | Aktifkan / nonaktifkan user | Admin |
| GET | `/dashboard` | Statistik admin + aktivitas terbaru + riwayat perubahan | Admin |
| GET | `/iso-standards` | List ISO standard; query `isActive`, `pageNumber`, `pageSize` | Login |
| GET | `/iso-standards/{id}` | Detail ISO standard | Login |
| POST | `/iso-standards` | Buat ISO standard | Admin |
| PUT | `/iso-standards/{id}` | Update ISO standard | Admin |
| PATCH | `/iso-standards/{id}/status` | Aktifkan / nonaktifkan ISO standard | Admin |
| GET | `/spc-units` | List unit SPC; query `isActive`, `pageNumber`, `pageSize` | Login |
| GET | `/spc-units/{id}` | Detail unit SPC | Login |
| POST | `/spc-units` | Buat unit SPC | Admin |
| PUT | `/spc-units/{id}` | Update unit SPC | Admin |
| PATCH | `/spc-units/{id}/status` | Aktifkan / nonaktifkan unit SPC | Admin |

- Setiap aksi tulis Admin dicatat pada `AdminActivityLog` (CREATE/UPDATE/DELETE/ACTIVATE/DEACTIVATE).
- ISO standard & unit SPC **tidak** punya endpoint `DELETE`; penonaktifan memakai `PATCH .../status`.
- Constraint database hanya mengizinkan **satu** akun `Admin` berstatus `Active`
  (partial unique index `idx_single_admin`, migration `AddSingleAdminConstraint`).

### 7.7 📋 Audit Plan — `/api/audit-plans`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | List audit plan; query `pageNumber`, `pageSize`, `operational`, `filter` | Login |
| GET | `/{id}` | Detail audit plan beserta schedule & auditor | Login |
| POST | `/` | Buat audit plan baru | Admin, QM |
| PUT | `/{id}` | Update audit plan | Admin, QM |
| DELETE | `/{id}` | Hapus audit plan | Admin, QM |

---

### 7.8 🗓️ Audit Session — `/api/audit-sessions`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| POST | `/` | Mulai sesi audit dari sebuah schedule | Admin, QM, AuditorInternal |
| GET | `/{id}` | Detail sesi audit | Login |
| GET | `/by-schedule/{scheduleId}` | Sesi berdasarkan schedule | Login |
| PATCH | `/{id}/complete` | Tandai sesi selesai | Admin, QM, AuditorInternal |
| PATCH | `/{id}/cancel` | Batalkan sesi | Admin, QM |
| POST | `/{sessionId}/summary` | Simpan summary **dan** menutup sesi | Login |
| GET | `/{sessionId}/summary` | Ambil summary sesi | Login |

- `POST /` idempotent terhadap schedule: bila sesi sudah ada, respons `200` berisi
  `{ message: "Sesi audit sudah ada", data: { sessionId, status } }`.
- `AuditorInternal` hanya boleh memulai sesi untuk schedule dengan `AuditorId` miliknya (selain itu `403`).
- Summary hanya bisa dibuat sekali per sesi; sesi berstatus `Cancelled` tidak bisa diberi summary.

---

### 7.9 ✅ Audit Response — `/api/audit-responses`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| POST | `/batch` | Submit jawaban checklist sekaligus | Admin, QM, AuditorInternal |
| POST | `/progress` | Simpan progress jawaban sementara | Admin, QM, AuditorInternal |
| GET | `/by-session/{sessionId}` | Jawaban berdasarkan sesi; query `pageNumber`, `pageSize` | Login |

Nilai jawaban disimpan sebagai string enum: `Conform`, `NotConform`, `NotApplicable`
(lihat `AuditResponse.Answer`). Evidence hanya boleh diunggah untuk jawaban `Conform`.

---

### 7.10 📝 Finding — `/api/findings`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | List finding + filter | Login |
| GET | `/{id}` | Detail finding | Login |
| GET | `/without-capa` | Finding yang belum memiliki CAPA | Login |
| GET | `/by-session/{sessionId}` | Finding berdasarkan sesi | Admin, QM, AuditorInternal |
| POST | `/` | Catat finding baru | Login |
| PUT | `/{id}` | Update finding | Login |
| PATCH | `/{id}/status` | Ubah status finding | Admin, QM |
| DELETE | `/{id}` | Hapus finding | Admin |

**Query parameters `GET /api/findings`:**

| Parameter | Tipe | Keterangan |
|---|---|---|
| `status` | string | `Open`, `InProgress`, `Closed`. Alias: `open`, `inprogress`, `in_progress`, `In Progress`, `in-progress`, `closed` |
| `categoryName` | string | Nama kategori, contoh `Minor NC` |
| `from` | ISO datetime | `FoundAt >= from` |
| `to` | ISO datetime | `FoundAt <= to` |
| `operational` | bool | `true` = hanya finding milik auditor yang sedang login |
| `pageNumber` / `pageSize` | int | Pagination (lihat bagian 8) |

- Hasil diurutkan `FoundAt` terbaru lebih dulu.
- Nilai `status` tidak valid → `400 { "message": "Status tidak valid. Gunakan Open, InProgress, atau Closed." }`.
- Contoh: `GET /api/findings?status=In%20Progress&categoryName=Minor%20NC`.

---

### 7.11 🔧 CAPA — `/api/capas`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | List CAPA; query `statusName`, `operational`, `pageNumber`, `pageSize` | Login |
| GET | `/overdue` | CAPA yang melewati deadline; query `pageNumber`, `pageSize` | Login |
| GET | `/{id}` | Detail CAPA (actions, closeout, PIC) | Login |
| POST | `/finding/{findingId}` | Buat CAPA dari finding | QM, AuditorInternal |
| PUT | `/{id}` | Update CAPA (root cause, aksi, deadline, PIC) | QM, AuditorInternal |
| PATCH | `/{id}/status` | Ubah status CAPA | Login |
| POST | `/{id}/actions` | Tambah action CAPA | QM, AuditorInternal |
| POST | `/{id}/closeout` | Close out CAPA + verifikasi efektivitas | Admin, QM, AuditorInternal |
| DELETE | `/{id}` | Hapus CAPA | Admin, QM |

- Satu finding hanya boleh memiliki satu CAPA (relasi 1–1 `Finding` ↔ `CAPA`).
- Status CAPA dinamis dari tabel `CapaStatuses` (default seed: `Open`, `In Progress`, `Closed`);
  `IsTerminal = true` menandai status akhir.

### 7.12 📋 Checklist — `/api/checklists`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | List template checklist; query `isoStandardId`, `departmentId`, `isSystemTemplate`, `pageNumber`, `pageSize` | Admin, QM, AuditorInternal |
| GET | `/{id}` | Detail template + item | Admin, QM, AuditorInternal |
| GET | `/{id}/items` | Item checklist; query `pageNumber`, `pageSize` | Login |
| POST | `/` | Buat template checklist | Admin |
| PUT | `/{id}` | Update template & item | Admin |
| DELETE | `/{id}` | Hapus template | Admin |

- Template dengan `IsSystemTemplate = true` (hasil seeder) **tidak dapat dihapus** →
  `400 { "message": "Template sistem tidak dapat dihapus" }`.
- Kombinasi `Title` + `DepartmentId` unik.

---

### 7.13 📊 Dashboard — `/api/dashboard`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/summary` | Summary card dashboard; query `year` | Login |
| GET | `/compliance-score` | Compliance score per department; query `year` | Login |
| GET | `/audit-schedule` | Jadwal audit bulanan; query `month`, `year` | Login |
| GET | `/monthly-report` | Laporan bulanan; query `month`, `year` | Login |

---

### 7.14 📈 Quality Scores — `/api/quality-scores`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/trend` | Quality trend per bulan (yearly); query `year` | Login |
| GET | `/department-trend` | Compliance trend per department + perbandingan bulan lalu; query `timeframe` | Login |
| GET | `/overall-trend` | Overall compliance trend; query `timeframe` | Login |

- `timeframe`: `all` (default), `3m`, `6m`, `1y`.
- Response `department-trend` menyertakan `previousScore`, `difference`, dan `trend`
  (`"up"`, `"down"`, `"stable"`).
- Label periode memakai nama bulan penuh, mis. `"August 2026"`.

---

### 7.15 🧪 SPC — `/api/spc`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| POST | `/analyze` | Upload data Excel lalu hitung analisis SPC | Login |
| GET | `/list-units` | List unit SPC; query `pageNumber`, `pageSize` | Login |
| GET | `/history` | Riwayat analisis; query `period` (default `3m`), `productName`, `status`, `pageNumber`, `pageSize` | Login |
| GET | `/{id}` | Detail hasil analisis | Login |

`POST /api/spc/analyze` memakai **multipart/form-data**:

| Field | Tipe | Wajib | Keterangan |
|---|---|---|---|
| `file` | file | ✅ | `.xlsx` atau `.xls`, minimal **2** nilai numerik |
| `lsl` | double | ✅ | Lower specification limit, harus `< usl` |
| `usl` | double | ✅ | Upper specification limit |
| `target` | double | ❌ | Nilai target |
| `unit` | string | ❌ | Satuan pengukuran |
| `productName` | string | ✅ | Nama produk |
| `description` | string | ❌ | Catatan tambahan |

Hasil analisis (mean, stdev, Cp/Cpk, batas kontrol, stabilitas) disimpan pada `SpcAnalyses`,
dengan `DataPoints` disimpan sebagai `jsonb`.

---

### 7.16 📄 Audit Report — `/api/audit-reports`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | List audit yang sudah completed; query `standard`, `department`, `year`, `pageNumber`, `pageSize` | Login |
| GET | `/{sessionId}` | Detail laporan audit lengkap (schedule, finding, CAPA, responses, summary) | Login |

---

### 7.17 🖨️ PDF — `/api/pdf`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/audit-report/{sessionId}` | Generate & unduh PDF laporan audit (`application/pdf`) | Login |
| GET | `/audit-report/{sessionId}/link` | Generate PDF, simpan ke storage, balikan `{ pdfUrl }` (berlaku 7 hari) | Login |

### 7.18 📁 Upload / Evidence — `/api/uploads`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| POST | `/finding/{findingId}` | Upload evidence untuk finding (multipart, field `file`) | Login |
| POST | `/capa-action/{actionId}` | Upload evidence untuk CAPA action | Login |
| POST | `/audit-response/{responseId}` | Upload evidence jawaban audit (**hanya** jawaban `Conform`) | Login |
| GET | `/finding/{findingId}` | List file evidence finding; query `pageNumber`, `pageSize` | Login |
| GET | `/audit-response/{responseId}` | List file evidence jawaban audit; query `pageNumber`, `pageSize` | Login |
| GET | `/file/{fileId}` | Metadata satu file + URL akses | Login |
| DELETE | `/{fileId}` | Hapus file evidence | Login (Admin/QM atau pemilik data) |

Respons upload: `{ fileId, fileName, url }`. Aturan validasi file ada di
[bagian 13](#13-upload-file--evidence).

---

### 7.19 🏢 Department — `/api/departments`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | List department; query `pageNumber`, `pageSize` | Login |
| GET | `/{id}` | Detail department | Login |
| POST | `/` | Buat department | Admin |
| PUT | `/{id}` | Update department | Admin |
| PATCH | `/{id}/status` | Aktifkan / nonaktifkan department | Admin |
| POST | `/{id}/logo` | Upload logo department | Admin |
| DELETE | `/{id}/logo` | Hapus logo department | Admin |
| DELETE | `/{id}` | Hapus department | Admin |

`Name` dan `Code` department unik; department juga menyimpan `Color` (hex aksen) dan
`LogoUrl` (path logo di storage).

---

### 7.20 ⚙️ System Configuration — `/api/system-config`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/timezone/options` | Daftar opsi timezone Indonesia | Admin |
| GET | `/timezone` | Ambil konfigurasi timezone | Admin |
| PUT | `/timezone` | Ubah timezone | Admin |
| GET | `/date-format` | Ambil konfigurasi format tanggal | Admin |
| PUT | `/date-format` | Ubah format tanggal | Admin |
| GET | `/finding-categories` | List kategori finding; query `pageNumber`, `pageSize` | Login |
| POST | `/finding-categories` | Buat kategori finding | Admin |
| PUT | `/finding-categories/{id}` | Update kategori finding | Admin |
| DELETE | `/finding-categories/{id}` | Hapus kategori finding | Admin |
| GET | `/capa-statuses` | List status CAPA; query `includeInactive`, `pageNumber`, `pageSize` | Login |
| POST | `/capa-statuses` | Buat status CAPA | Admin |
| PUT | `/capa-statuses/{id}` | Update status CAPA | Admin |
| DELETE | `/capa-statuses/{id}` | Hapus status CAPA | Admin |

- Nilai `CapaStatus` diurutkan berdasarkan `OrderIndex`, memiliki `HexaCode` dan flag
  `IsTerminal`; penghapusan status yang masih dipakai CAPA ditolak.
- Konfigurasi disimpan di tabel `SystemConfigs` (`Key`: `TimeZone`, `DateFormat`) dan dibaca
  `ConfigService` dengan cache 5 menit.

---

### 7.21 ❤️ Health — `/api/health`

| Method | Endpoint | Deskripsi | Akses |
|---|---|---|---|
| GET | `/` | Cek status server | Publik |

```json
{
  "status": "ok",
  "timestamp": "2026-08-21T02:15:00Z",
  "timestampFormatted": "21 August 2026, 09:15",
  "environment": "Production",
  "version": "1.0.0"
}
```

---

## 8. Pagination, Filtering & Sorting

Endpoint list yang mendukung pagination menerima `pageNumber` (mulai dari 1) dan `pageSize`
(1–100). Pagination **hanya aktif** jika salah satu parameter dikirim; tanpa parameter,
jumlah data dan bentuk JSON tetap seperti sebelumnya.

Daftar endpoint yang sudah mendukung pagination:

| Modul | Endpoint |
|---|---|
| Admin | `GET /api/admin/users`, `GET /api/admin/iso-standards`, `GET /api/admin/spc-units` |
| User | `GET /api/users`, `GET /api/users/auditors`, `GET /api/users/pic-candidates` |
| Profile | `GET /api/profile/recent-activity` |
| Audit Plan | `GET /api/audit-plans` |
| Audit Response | `GET /api/audit-responses/by-session/{sessionId}` |
| Audit Report | `GET /api/audit-reports` |
| Finding | `GET /api/findings`, `GET /api/findings/without-capa`, `GET /api/findings/by-session/{sessionId}` |
| CAPA | `GET /api/capas`, `GET /api/capas/overdue` |
| Checklist | `GET /api/checklists`, `GET /api/checklists/{id}/items` |
| SPC | `GET /api/spc/list-units`, `GET /api/spc/history` |
| Upload | `GET /api/uploads/finding/{findingId}`, `GET /api/uploads/audit-response/{responseId}` |
| Department | `GET /api/departments` |
| System Config | `GET /api/system-config/finding-categories`, `GET /api/system-config/capa-statuses` |

Bentuk data:

```json
{
  "currentPage": 1,
  "totalPages": 5,
  "pageSize": 10,
  "totalCount": 47,
  "hasPrevious": false,
  "hasNext": true,
  "data": [ ]
}
```

- Saat pagination aktif, field `total`/`totalCount` berisi jumlah **seluruh** data yang cocok
  dengan filter, sedangkan `data` berisi halaman yang diminta.
- Endpoint yang semula mengembalikan array **tetap** mengembalikan array; informasi total dan
  halaman tersedia pada header respons:

| Header | Isi |
|---|---|
| `X-Total-Count` | Jumlah seluruh data yang cocok |
| `X-Total-Pages` | Jumlah halaman |
| `X-Current-Page` | Halaman yang dikembalikan |
| `X-Page-Size` | Ukuran halaman |

- Nilai `pageNumber < 1`, `pageSize < 1`, atau `pageSize > 100` menghasilkan
  `ArgumentOutOfRangeException` dari `PaginationHelper` (lihat [bagian 18](#18-catatan-teknis--known-issues)).
  Beberapa controller juga memasang `[Range(1, 100)]` pada `pageSize` sehingga langsung
  dipotong menjadi `400` validasi.
- Contoh: `GET /api/findings?status=Open&pageNumber=2&pageSize=25`.

**Sorting standar:** finding diurutkan `FoundAt` terbaru lebih dulu, activity
`OrderByDescending(timestamp)`, dan status CAPA berdasarkan `OrderIndex`.

---

## 9. Format Tanggal pada Response

Semua response yang membawa tanggal mengirim **dua representasi**:

| Representasi | Contoh | Kegunaan |
|---|---|---|
| ISO 8601 (field lama) | `"2026-08-21T02:15:00Z"` | Sorting, filtering, parsing, perhitungan waktu |
| Human readable (`*Formatted`) | `"21 August 2026"` / `"21 August 2026, 14:30"` | Langsung ditampilkan di UI |

| Tipe field | Format | Contoh |
|---|---|---|
| Tanggal (tanpa jam) | `dd MMMM yyyy` | `"21 August 2026"` |
| Timestamp | `dd MMMM yyyy, HH:mm` | `"21 August 2026, 14:30"` |
| Bulan (quality score) | `MMMM yyyy` | `"August 2026"` |

- Implementasi: `Helpers/DateHelper.cs` — culture `en-US`, zona **WIB (Asia/Jakarta)**.
- Nilai `DateTime` dari database diperlakukan sebagai **UTC** (termasuk saat Npgsql mengembalikan
  `DateTimeKind.Unspecified` karena `Npgsql.EnableLegacyTimestampBehavior`), lalu dikonversi ke WIB.
- `DateOnly` (mis. `CAPA.Deadline`) diformat tanpa konversi timezone.
- Field `*Formatted` bertipe `string?` dan bernilai `null` bila tanggal sumber `null`.
- Sifatnya **additive/non-breaking**; field ISO lama tidak diubah.
- Daftar lengkap field `*Formatted` per endpoint ada di [`docs/CHANGELOG.md`](../docs/CHANGELOG.md).

> ⚠️ Gunakan `*Formatted` **hanya untuk ditampilkan**. Untuk sorting, filtering, countdown,
> atau perhitungan selisih waktu, tetap pakai field ISO.

---

## 10. Autentikasi & Keamanan

### 10.1 Alur autentikasi

```
Register → OTP dikirim ke email → verify-email → status Active → bisa login

Lupa password:
forgot-password/request-otp → forgot-password/verify-otp (dapat resetToken)
→ forgot-password/reset

Ganti email:
request-email-change-otp → verify-email-change
```

### 10.2 JWT

- Skema: `JwtBearerDefaults.AuthenticationScheme`, HMAC simetris dengan `Jwt:Key`.
- Validasi: `ValidateIssuer`, `ValidateAudience`, `ValidateLifetime`, `ValidateIssuerSigningKey`.
- Claim utama: `NameIdentifier` (user id), `Name` (email/nama), `Role`.
- Respons login: `{ token, role, fullName }` dengan `role` hasil normalisasi
  (`Auditor` → `AuditorInternal`).

### 10.3 OTP & reset password

| Aturan | Nilai |
|---|---|
| Panjang OTP | 4 digit (1000–9999) |
| Masa berlaku OTP | 5 menit |
| Penyimpanan OTP | Hash BCrypt pada `User.OtpCode` |
| Maksimum percobaan | 5 kali → lockout 15 menit (`OtpLockoutEnd`) |
| Reset token | 32 byte acak (hex), disimpan sebagai SHA-256, berlaku 10 menit |
| Perbandingan reset token | `CryptographicOperations.FixedTimeEquals` (constant time) |

### 10.4 Rate limiting

Policy `"otp"` = **fixed window 5 request / 5 menit**, tanpa queue. Diterapkan pada endpoint:

- `POST /api/auth/verify-email`
- `POST /api/auth/resend-otp`
- `POST /api/auth/forgot-password/request-otp`
- `POST /api/auth/forgot-password/verify-otp`
- `POST /api/auth/request-email-change-otp`
- `POST /api/auth/verify-email-change`

Melebihi batas → `429 Too Many Requests`.

### 10.5 Validasi user aktif

`ValidateUserFilter` dijalankan global untuk semua request terautentikasi. User harus
`Status = Active` dan `EmailVerified = true`; hasil di-cache 5 menit dan cache dihapus saat
status berubah. Endpoint `AuthController` yang tidak memakai `[Authorize]` tetap dapat diakses.

### 10.6 Password

| Alur | Aturan |
|---|---|
| Register | Minimal 6 karakter |
| Reset password | Minimal 6 karakter + konfirmasi sama |
| Change password | Minimal 8 karakter, huruf besar & kecil, angka, karakter spesial, tidak sama dengan yang lama |

Password disimpan dengan `BCrypt.HashPassword`.

### 10.7 CORS & batas request

| Pengaturan | Nilai |
|---|---|
| Allowed origins | `http://localhost:5173`, `https://qualitrack.my.id`, `https://www.qualitrack.my.id` |
| Allowed header / method | Semua |
| Credentials | Diizinkan |
| Exposed header | `X-Total-Count`, `X-Total-Pages`, `X-Current-Page`, `X-Page-Size` |
| Max request body | 10 MB (Kestrel) |

Origin lain akan ditolak browser — tambahkan pada `Program.cs` bila frontend baru dipakai.

---

## 11. Role & Status User

### 11.1 Role

| Role | Keterangan |
|---|---|
| `Admin` | Akses penuh; hanya boleh ada **satu** akun (constraint DB) |
| `QualityManager` | Kelola audit plan, CAPA, user; lihat semua data |
| `AuditorInternal` | Auditor internal; dibatasi pada jadwal/sesi miliknya saat mode operasional |
| `Auditee` | Pihak yang diaudit; boleh mencatat finding dan mengubah status CAPA |

- Konstanta: `Models/UserRoles.cs` (`UserRoles`, `UserStatuses`, `AdminActions`).
- `Auditor` adalah alias yang dinormalisasi menjadi `AuditorInternal`.
- Registrasi mandiri tidak mengizinkan role `Admin`.

### 11.2 Status user

| Status | Arti |
|---|---|
| `Pending` | Baru daftar, email belum diverifikasi |
| `Active` | Email terverifikasi, dapat login |
| `Inactive` | Dinonaktifkan admin, ditolak `ValidateUserFilter` (`401`) |

`POST /api/auth/verify-email` mengubah `Pending` → `Active`.

---

## 12. Database, Migration & Seeder

### 12.1 Entity (21 tabel)

| Entity | Keterangan singkat |
|---|---|
| `User` | Akun pengguna (role, status, OTP, reset token, foto profil) |
| `Department` | Master departemen (`Name`/`Code` unik, logo, warna) |
| `IsoStandard` | Master standar ISO (`Code` unik) |
| `SpcUnit` | Master satuan SPC (`Name` unik, `Symbol`) |
| `AuditPlan` | Rencana audit per tahun/standar (`AuditPriority`: `Common`/`Priority`) |
| `AuditSchedule` | Jadwal audit per departemen pada sebuah plan + auditor |
| `Checklist` | Template checklist (`IsSystemTemplate`, unik per `Title` + `DepartmentId`) |
| `ChecklistItem` | Butir pertanyaan checklist (`ClauseRef`, `OrderIndex`) |
| `AuditSession` | Sesi audit yang dijalankan dari schedule (`InProgress`/`Completed`/`Cancelled`) |
| `AuditResponse` | Jawaban per item checklist (`Conform`/`NotConform`/`NotApplicable`) |
| `AuditSummary` | Ringkasan hasil sesi (1–1 dengan sesi) |
| `Finding` | Temuan (`Open`/`InProgress`/`Closed`, kategori, klausul, reporter) |
| `FindingCategory` | Kategori temuan (`Minor NC`, `Major NC`, `Observation`) |
| `CAPA` | Tindakan perbaikan (1–1 dengan finding, PIC, deadline, status) |
| `CAPAAction` | Langkah pelaksanaan CAPA + bukti |
| `CloseOutVerification` | Verifikasi efektivitas CAPA (1–1 dengan CAPA) |
| `CapaStatus` | Status CAPA dinamis (`OrderIndex`, `IsTerminal`, `HexaCode`) |
| `EvidenceFile` | Bukti untuk finding / audit response / CAPA action |
| `SpcAnalysis` | Hasil analisis SPC (Cp/Cpk, UCL/LCL, `DataPoints` jsonb) |
| `SystemConfig` | Konfigurasi `Key`–`Value` (`TimeZone`, `DateFormat`) |
| `AdminActivityLog` | Audit trail aksi admin |

### 12.2 Relasi utama

```
AuditPlan 1 ── N AuditSchedule ── N AuditSession ── 1 AuditSummary
                                      │
                                      ├── N AuditResponse ── N EvidenceFile
                                      └── N Finding ── 1 CAPA ── 1 CloseOutVerification
                                                        │        └── N CAPAAction ── N EvidenceFile
                                                        └── N FindingCategory / CapaStatus / User(PIC)

Checklist 1 ── N ChecklistItem      Checklist N ── 1 IsoStandard / Department
```

- `Finding` ↔ `CAPA`: satu-satu (`HasForeignKey<CAPA>(FindingId)`).
- `CAPA` ↔ `CloseOutVerification`: satu-satu.
- `EvidenceFile` bersifat **polimorfik**: `FindingId`, `AuditResponseId`, atau `CapaActionId`
  (semua nullable, `ON DELETE CASCADE`).
- `Finding.CategoryId` dan `CAPA.StatusId` memakai `DeleteBehavior.Restrict`.

### 12.3 Index & constraint penting

| Tabel | Index / constraint |
|---|---|
| `User` | unique `Email`; partial unique index `idx_single_admin` (satu `Admin` berstatus `Active`) |
| `Department` | unique `Name`, unique `Code` |
| `IsoStandard` | unique `Code` |
| `SpcUnit` | unique `Name` |
| `Checklist` | unique (`Title`, `DepartmentId`) |
| `FindingCategory` / `CapaStatus` / `SystemConfig` | unique `Name` / `Name` / `Key` |
| `Finding` | index `Status`, `CategoryId` |
| `CAPA` | index (`StatusId`, `Deadline`), `StatusId` |
| `AuditSession` | index `ScheduleId`, (`Status`, `CompletedAt`) |
| `EvidenceFile` | index `FindingId`, `AuditResponseId`, `CapaActionId` |

### 12.4 Migration

- Total **48 migration** di `Migrations/`, dari `20260424084515_InitialCreate` sampai
  `20261107134030_AddSingleAdminConstraint`.
- Migrasi dijalankan **otomatis saat startup** (bukan environment `Test`) dan log jumlah
  pending migration dicetak ke konsol.
- Perintah manual:

```bash
dotnet ef migrations add NamaMigrasi
dotnet ef database update
dotnet ef migrations list
```

### 12.5 Seeder (`Data/DbSeeder.cs`)

Dijalankan setiap startup dan bersifat idempoten (hanya mengisi tabel yang masih kosong untuk
kategori/status; template checklist dicek per `Title` + `Department`):

| Data | Isi |
|---|---|
| `FindingCategory` | `Minor NC`, `Major NC`, `Observation` |
| `CapaStatus` | `Open` (OrderIndex 1), `In Progress` (2), `Closed` (3, `IsTerminal`) |
| `Checklist` | 12 template sistem (`IsSystemTemplate = true`): ISO 9001, ISO 14001, dan GMP untuk departemen Warehouse, Production, QC, Packaging |

> ⚠️ Seeder **tidak** membuat akun user. Akun `Admin` pertama harus dibuat manual
> (insert langsung ke tabel `Users` dengan `PasswordHash` BCrypt, atau lewat prosedur tim),
> setelah itu pembuatan admin lain otomatis ditolak constraint `AddSingleAdminConstraint`.

---

## 13. Upload File & Evidence

| Aturan | Nilai |
|---|---|
| Ukuran maksimum | **10 MB** (Kestrel `MaxRequestBodySize` dan `FileValidationService`) |
| Ekstensi diizinkan | `.jpg`, `.jpeg`, `.png`, `.pdf` |
| Validasi tambahan | Magic bytes (JPEG `FFD8FF`, PNG `89504E47`, PDF `%PDF`) + decoding gambar via SkiaSharp (`SKCodec`) |
| Nama file | `{Guid:N}_{yyyyMMddHHmmss}` + ekstensi asli |
| Lokasi (local) | `{ContentRoot}/uploads`, diakses publik pada `/uploads/**` |
| Lokasi (S3) | key `uploads/{guid}_{namafile}` + presigned URL |

Pesan error validasi yang mungkin diterima:

| Kondisi | Pesan |
|---|---|
| File kosong | `File tidak boleh kosong.` |
| Terlalu besar | `Ukuran file maksimal 10 MB. File Anda {n} MB.` |
| Ekstensi salah | `Ekstensi file tidak diizinkan. Gunakan: .jpg, .jpeg, .png, .pdf.` |
| Isi tidak cocok | `File tidak sesuai dengan tipe yang dideklarasikan.` |

Khusus `POST /api/spc/analyze`, file yang diterima adalah **`.xlsx` / `.xls`** (minimal 2 nilai
numerik) dengan validasi terpisah di `SpcController`.

---

## 14. Caching & Performa

### 14.1 Cache (`IMemoryCache`)

| Endpoint | Key cache | TTL |
|---|---|---|
| `GET /api/dashboard/summary` | `dashboard_summary_{year}` | 5 menit |
| `GET /api/dashboard/compliance-score` | `compliance_score_{year}` | 10 menit |
| `GET /api/dashboard/audit-schedule` | `audit_schedule_{year}_{month}` | 15 menit |
| `GET /api/quality-scores/trend` | `quality_trends_{year}` | 15 menit |
| `GET /api/admin/dashboard` | `admin_dashboard_{adminId}` | 5 menit |
| Semua endpoint terautentikasi | `user_status_{userId}` (dari `ValidateUserFilter`) | 5 menit |

- `ConfigService` menyimpan `TimeZone` & `DateFormat` selama 5 menit per instance (scoped).
- Cache di memori proses: bila API dijalankan lebih dari satu replika, tiap replika punya cache sendiri.
- `Helpers/CacheKeys.cs` & `Helpers/CacheInvalidator.cs` menyediakan helper invalidasi
  (`dashboard_summary`, `compliance_score`, `monthly_report`, `quality_trends`, `dept_trend_*`),
  namun **belum dipakai** oleh controller/service mana pun (lihat bagian 18).

### 14.2 Optimasi yang sudah diterapkan

| Area | Implementasi |
|---|---|
| DbContext | `AddDbContextPool` (pool 32), `CommandTimeout(30)` |
| Query | `AsNoTracking`, `AsSplitQuery` (laporan PDF), projection ke DTO, `Take(n)` di database |
| Index | Index khusus `Finding`, `CAPA`, `AuditSession`, `EvidenceFile` (lihat bagian 12.3) |
| Transfer | Response compression gzip (`Fastest`) untuk HTTP & HTTPS |
| Startup | Migrasi + seeder sekali saat boot, bukan per request |
| Observability | Middleware stopwatch mencetak `[PERF] {method} {path} → {status} \| {ms}` dan `[SLOW]` bila > 500 ms |

---

## 15. Testing

### 15.1 Struktur

| Kelompok | File |
|---|---|
| Base & helper | `BaseIntegrationTest`, `TestWebApplicationFactory`, `TestAuthHelper`, `TestEmailService`, `TestStorageService`, `TestIsolatedStorageService` |
| Authorization & security | `AuthorizationTests`, `AuditBatchAuthorizationTests`, `UploadRemediationTests` |
| Isolasi data & storage | `DatabaseIsolationTests`, `StorageIsolationTests`, `PoolingIntegrationTests` |
| Pagination & filtering | `PaginationTests`, `PaginationHelperTests`, `OperationalListTests` |
| Endpoint & dashboard | `HealthEndpointTests`, `MonthlyDashboardTests` |
| SPC | `SpcImportIntegrationTests`, `SpcImportPerformanceTests` |
| Performa & index | `IndexPerformanceTests`, `RuntimePerformanceTests`, `MonthlyReportPerformanceTests`, `PdfAndStoragePerformanceTests` |
| PDF | `PdfLoggingTests` |

Total: **18 kelas test** + 6 base/helper, memakai PostgreSQL **nyata** (bukan InMemory) dan
storage sementara di direktori temp.

### 15.2 Prasyarat test

- Environment **`ASPNETCORE_ENVIRONMENT=Test`** wajib; `TestWebApplicationFactory` langsung gagal
  bila tidak diset.
- Instance PostgreSQL **terisolasi** + variabel berikut (semua wajib, ada guard di factory):

| Variable | Fungsi |
|---|---|
| `TEST_POSTGRES_HOST` | Host PostgreSQL test |
| `TEST_POSTGRES_PORT` | Port PostgreSQL test |
| `TEST_POSTGRES_USER` | User database test |
| `TEST_POSTGRES_PASSWORD` | Password database test |
| `TEST_POSTGRES_MARKER` | Penanda identitas database (`app.test_marker`) untuk mencegah test mengenai database non-test |

Setiap factory membuat database baru `qualitrack_test_{guid}` lalu menjalankan migrasi dan
seed user test (Admin & QualityManager dengan GUID tetap).

### 15.3 Menjalankan test

**Cara utama (Linux / WSL / Git Bash / CI):**

```bash
dotnet build QualiTrack.sln --configuration Release
bash run-integration-tests.sh
```

Script tersebut otomatis:

1. Menjalankan container `postgres:16-alpine` di port acak (hanya `127.0.0.1`).
2. Mengisi `app.test_marker` pada database untuk verifikasi identitas.
3. Menjalankan `dotnet test QualiTrack.Tests/QualiTrack.Tests.csproj -c Release --no-build`.
4. Menghapus container pada `EXIT`.

Opsi tambahan bisa diteruskan langsung, mis.
`bash run-integration-tests.sh --filter "FullyQualifiedName~PaginationTests"`.

**Cara manual** (mis. dari PowerShell dengan PostgreSQL test yang sudah berjalan):

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Test"
$env:TEST_POSTGRES_HOST = "127.0.0.1"
$env:TEST_POSTGRES_PORT = "5433"
$env:TEST_POSTGRES_USER = "test_user"
$env:TEST_POSTGRES_PASSWORD = "test_pass"
$env:TEST_POSTGRES_MARKER = "test_marker"
dotnet test QualiTrack.Tests/QualiTrack.Tests.csproj -c Release
```

### 15.4 CI

`.github/workflows/test.yml` berjalan pada `push` ke `main`, `develop`, `feat/*` dan `pull_request`
ke `main`, `develop`:

1. `dotnet restore QualiTrack.sln`
2. `dotnet build QualiTrack.sln -c Release --no-restore -warnaserror:MSB3277`
3. `docker pull postgres:16-alpine`
4. `bash run-integration-tests.sh`
5. `dotnet publish QualiTrack.csproj -c Release -o ./publish --no-restore`
6. Verifikasi `QualiTrack.Tests` **tidak** ikut ke output publish

---

## 16. Deployment

### 16.1 Docker image

`Dockerfile` memakai multi-stage build:

| Stage | Base image | Isi |
|---|---|---|
| `build` | `mcr.microsoft.com/dotnet/sdk:10.0` | `dotnet restore` → `dotnet publish -c Release -o /app/publish` |
| `runtime` | `mcr.microsoft.com/dotnet/aspnet:10.0` | install `libgssapi-krb5-2` (dibutuhkan Npgsql/Kerberos), `mkdir /app/uploads`, `EXPOSE 5144`, entrypoint `dotnet QualiTrack.dll` |

### 16.2 Compose

| File | Service | Catatan |
|---|---|---|
| `docker-compose.yml` | `db` | `postgres:16-alpine`, volume `postgres_data`, healthcheck `pg_isready` |
| | `minio` | `minio/minio`, port `9000` (API) & `9001` (console), volume `minio_data` |
| | `api` | build `.`, port `5144:5144`, `ASPNETCORE_ENVIRONMENT=Production`, volume `uploads_data` → `/app/uploads`, `depends_on: db (healthy)` |
| `docker-compose.dev.yml` | `db-dev` | PostgreSQL terpisah, database `qualitrack_dev` |
| | `api-dev` | Port `5145:5144`, `ASPNETCORE_ENVIRONMENT=Development`, storage lokal |

- Kredensial API di Compose datang dari variabel: `POSTGRES_DB`, `POSTGRES_USER`,
  `POSTGRES_PASSWORD`, `JWT_SECRET`, `OAUTH_PW`, plus `S3__*` untuk MinIO.
- Health check bawaan: `GET /api/health` (tanpa autentikasi) — cocok untuk monitoring/uptime probe.
- Migrasi **berjalan otomatis** saat container start; log `pending migrations count` dan
  `MigrateAsync done` bisa dipantau lewat `docker compose logs -f api`.

### 16.3 Deploy ke VPS

```bash
ssh d4@10.154.0.116
cd ~/apps/QualiTrack-backend
git pull origin main
docker compose down
docker compose up -d --build
docker compose logs -f api      # pantau migrasi & startup
```

Hal yang perlu dijaga saat deploy:

1. `.env` di server **tidak** ikut ter-commit (gitignored) — pastikan `JWT_SECRET`,
   `OAUTH_PW`, dan kredensial PostgreSQL tetap ada setelah `git pull`.
2. Volume `postgres_data`, `uploads_data`, dan `minio_data` harus persisten; tanpa itu data
   hilang saat container di-recreate.
3. Perubahan kode yang menambah migration akan otomatis diterapkan saat container start.
4. Bila memakai mode S3, endpoint/bucket/key harus dapat diakses dari dalam container
   (mis. `S3__Endpoint=http://minio:9000` untuk MinIO di jaringan Compose).

---

## 17. Troubleshooting

| Gejala | Penyebab umum | Solusi |
|---|---|---|
| `28P01: password authentication failed` | Kredensial `.env` / `appsettings.json` tidak cocok dengan akun PostgreSQL yang berjalan (sandi lama tetap tersimpan di volume) | Samakan `POSTGRES_*` dengan akun aktif, atau reset volume database secara sadar |
| `Connection string 'Supabase' not found` | Key `ConnectionStrings:Supabase` kosong / salah struktur | Isi connection string valid di `appsettings.json` atau `ConnectionStrings__Supabase` |
| Startup berhenti saat migrasi | Migration gagal (constraint/index sudah ada), atau DB belum siap | Baca log `pending migrations count`, jalankan `dotnet ef migrations list`, cek `docker compose logs db` |
| Swagger 404 | `ASPNETCORE_ENVIRONMENT` bukan `Development` | Jalankan dengan profil `http`/`https`, atau buka di environment non-production |
| `401` padahal token baru | `ValidateUserFilter`: user `Inactive` atau `EmailVerified = false` | Verifikasi email/aktifkan user lewat admin |
| `429` pada endpoint OTP | Rate limit `otp` (5 request / 5 menit) | Tunggu 5 menit atau naikkan limit di `Program.cs` |
| `403` saat mulai sesi audit | `AuditorInternal` mencoba memulai sesi untuk schedule milik auditor lain | Gunakan akun auditor pemilik schedule |
| Browser memblokir request (CORS) | Origin tidak ada di daftar `AllowFrontend` | Tambahkan origin pada konfigurasi CORS |
| Upload gagal `400` | Ekstensi bukan `.jpg/.jpeg/.png/.pdf`, magic bytes tidak cocok, atau > 10 MB | Sesuaikan file |
| Upload gagal `413` | Body melebihi `MaxRequestBodySize` 10 MB | Kompres/perkecil file |
| `S3 endpoint tidak ditemukan` | Mode S3 aktif tanpa `S3__Endpoint`/`AWS_ENDPOINT_URL` | Lengkapi konfigurasi S3 atau matikan `Storage__UseS3` |
| Evidence 404 setelah redeploy | File hilang karena `uploads` tidak dipersist | Pastikan volume `uploads_data` terpasang |
| OTP tidak terkirim | `OAUTH_PW` salah / App Password Gmail dicabut | Perbarui `OAUTH_PW` (App Password, bukan password akun) |
| Query list error pada `pageSize` ekstrem | `PaginationHelper` melempar `ArgumentOutOfRangeException` bila `pageNumber < 1`, `pageSize < 1`, atau `pageSize > 100` | Kirim `pageSize` dalam rentang 1–100 |

---

## 18. Catatan Teknis / Known Issues

Bagian ini mencatat temuan yang **tidak** diubah pada dokumentasi ini, agar tim tahu kondisi
sebenarnya saat membaca kode.

| # | Temuan | Dampak | Rekomendasi |
|---|---|---|---|
| 1 | `Middlewares/GlobalExceptionMiddleware.cs` **tidak terdaftar** di pipeline (`UseMiddleware` tidak dipanggil) | Exception tak tertangani memakai respons default ASP.NET Core (tanpa kontrak `{ message, timestamp, path }`) | Daftarkan setelah `UseCors` dan sebelum `UseAuthentication`, atau hapus file bila tidak dipakai |
| 2 | `Helpers/CacheInvalidator.cs` & sebagian `CacheKeys` (mis. `MonthlyReport`) **tidak dipakai** | Cache dashboard/trend hanya kedaluwarsa karena TTL (5–15 menit) setelah data berubah | Panggil `CacheInvalidator` dari endpoint tulis (finding, CAPA, sesi, dll.) |
| 3 | `.env` memakai key `POSTRGES_DB` (typo) sementara `Program.cs` membaca `POSTGRES_DB` | Override nama database dari `.env` tidak berefek; nilainya diambil dari connection string | Perbaiki key menjadi `POSTGRES_DB` |
| 4 | `docker-compose.yml` mengisi `S3__AccessKey` & `S3__SecretAccessKey`, sedangkan `S3StorageService` membaca `S3:AccessKeyId` / `S3:SecretAccessKey` / `AWS_ACCESS_KEY_ID` | Konfigurasi S3 dari Compose tidak terbaca; aplikasi gagal start bila mode S3 dipaksa | Samakan nama key (`S3__AccessKeyId`) dan tambahkan `Storage__UseS3` bila memang ingin mode S3 |
| 5 | `docker-compose.local.yml` disebut pada panduan lokal (bagian 2.3) tetapi **tidak ada** di repo | Perintah `docker compose -f docker-compose.yml -f docker-compose.local.yml up -d db` gagal | Tambahkan file override, atau jalankan `docker compose up -d db` lalu ekspos port manual |
| 6 | Seeder **tidak** membuat akun user | Tidak ada akun untuk login pertama kali | Seed admin awal lewat script/migrasi, atau dokumentasikan prosedur seeding manual |
| 7 | `PaginationHelper` melempar `ArgumentOutOfRangeException` | Dengan temuan #1, respons menjadi `500` (bukan `400`) untuk `pageNumber`/`pageSize` tidak valid di controller yang tidak memasang `[Range]` | Kembalikan `BadRequest` atau pasang `[Range]` konsisten di seluruh endpoint list |
| 8 | `appsettings.json` memakai placeholder `${JWT_SECRET}` / `${OAUTH_PW}` | Placeholder tidak di-expand otomatis; salah konfigurasi berujung `Jwt:Key` bukan 32 karakter minimum | Gunakan environment variable / `dotnet user-secrets`, atau jelaskan di onboarding |
| 9 | `QualityScoreController` masih mencantumkan role `Auditor` | Tidak berbahaya (claim selalu `AuditorInternal`), tetapi membingungkan | Ganti menjadi `UserRoles.AllRolesCsv` |
| 10 | `POST /api/auth/logout` tidak memakai `[Authorize]` dan tidak melakukan apa pun di server | Token tetap valid sampai `exp` karena JWT stateless | Hapus token di klien; pertimbangkan token revocation/blacklist bila perlu |
| 11 | `docker-compose.dev.yml` menuliskan kredensial database langsung di file | Risiko kredensial ikut ter-commit | Pindahkan ke `.env` |
| 12 | Contoh `.env` di repo berisi nilai secret nyata (JWT secret, password DB, App Password Gmail). File `.env` **tidak** ter-track git (`gitignore`), tetapi tetap hindari membagikan nilainya | Risiko kebocoran kredensial | Rotasi kredensial dan gunakan `.env.example` tanpa nilai nyata |

---

## Lampiran: Quick Reference

```bash
# Build & jalankan lokal
dotnet restore
dotnet run                                    # http://localhost:5146 (+ /swagger)

# Docker
docker compose up -d --build                  # db + minio + api (port 5144)
docker compose -f docker-compose.dev.yml up -d --build

# Database
dotnet ef migrations add NamaMigrasi
dotnet ef database update
dotnet ef migrations list

# Test (Linux/WSL/CI)
dotnet build QualiTrack.sln -c Release
bash run-integration-tests.sh

# Cek kesehatan API
curl http://localhost:5146/api/health
```

Dokumen terkait:

- [`docs/CHANGELOG.md`](../docs/CHANGELOG.md) — riwayat perubahan yang berdampak ke klien (Web & Mobile)
- [`QualiTrack.http`](QualiTrack.http) — contoh request manual di VS Code REST Client
- Swagger UI (`/swagger`) — daftar endpoint interaktif saat environment `Development`