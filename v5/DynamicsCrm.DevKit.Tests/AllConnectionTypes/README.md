# AllConnectionTypes — Live Test Workspace

Thư mục này chứa chứng chỉ test, file `.env` mẫu và các script kiểm chứng live cho từng Checkpoint của kế hoạch nâng cấp Dataverse Connection (DevKit CLI & MCP v5).

## Thông tin Certificate đã sinh sẵn trên máy local
- **Subject:** `CN=DevKit-Cert-Test`
- **Store:** `Cert:\CurrentUser\My`
- **Thumbprint:** `<CERT_THUMBPRINT>`
- **Hiệu lực đến:** `<YYYY-MM-DD>`
- **Public Key (để upload lên Azure Portal):** `certs\devkit-test.cer`
- **Private Key (gitignored, để test `--certpath`):** `certs\devkit-test.pfx` (password: `<PFX_PASSWORD>`)

## Bước thao tác trên Azure Portal (1 lần duy nhất cho Checkpoint 1)
1. Mở **https://portal.azure.com** và chọn đúng **Directory / Tenant** chứa Dataverse org `https://<your-org>.crm.dynamics.com`.
2. Vào **Microsoft Entra ID → App registrations** → mở App có Client ID `<CLIENT_ID>` (App này đã là Application User sẵn trên Dataverse).
3. Copy **Directory (tenant) ID** (tùy chọn: dán vào `DEVKIT_1_TENANT_ID` và `DEVKIT_2_TENANT_ID` trong `.env` nếu muốn test luôn `--tenantid`).
4. Vào **Certificates & secrets → tab Certificates → Upload certificate**:
   - Chọn file: `.\certs\devkit-test.cer`
   - Description: `DevKit-Cert-Test` → bấm **Add**.
   - Đợi ~30–60 giây để Entra ID đồng bộ.

## Chạy toàn bộ test Checkpoint 1 (tự động, không cần Ctrl+C)
```powershell
cd <repo-root>\v5\DynamicsCrm.DevKit.Tests\AllConnectionTypes
.\checkpoint1\run-all-checkpoint1.ps1
# Hoặc truyền thêm TenantId để test luôn --tenantid:
.\checkpoint1\run-all-checkpoint1.ps1 -TenantId "<TENANT_ID>"
```
