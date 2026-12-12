# AllConnectionTypes — Live Test Workspace

Thư mục này chứa chứng chỉ test, file `.env` mẫu và các script kiểm chứng live cho từng Checkpoint của kế hoạch nâng cấp Dataverse Connection (DevKit CLI & MCP v5).

## Thông tin Certificate đã sinh sẵn trên máy local
- **Subject:** `CN=DevKit-Cert-Test`
- **Store:** `Cert:\CurrentUser\My`
- **Thumbprint:** `6F3AFC6434662ABFD592A0E9BF58131E74BC82D7`
- **Hiệu lực đến:** `2027-12-12`
- **Public Key (để upload lên Azure Portal):** `certs\devkit-test.cer`
- **Private Key (gitignored, để test `--certpath`):** `certs\devkit-test.pfx` (password: `DevKitTest!2026`)

## Bước thao tác trên Azure Portal (1 lần duy nhất cho Checkpoint 1)
1. Mở **https://portal.azure.com** và chọn đúng **Directory / Tenant** chứa Dataverse org `https://dynamics-crm-devkit-v4.crm.dynamics.com`.
2. Vào **Microsoft Entra ID → App registrations** → mở App có Client ID `1a60a5c2-d04c-4b26-8f86-9d6ce0616799` (App này đã là Application User sẵn trên Dataverse).
3. Copy **Directory (tenant) ID** (tùy chọn: dán vào `DEVKIT_1_TENANT_ID` và `DEVKIT_2_TENANT_ID` trong `.env` nếu muốn test luôn `--tenantid`).
4. Vào **Certificates & secrets → tab Certificates → Upload certificate**:
   - Chọn file: `D:\github\Dynamics-Crm-DevKit\v5\DynamicsCrm.DevKit.Tests\AllConnectionTypes\certs\devkit-test.cer`
   - Description: `DevKit-Cert-Test` → bấm **Add**.
   - Đợi ~30–60 giây để Entra ID đồng bộ.

## Chạy toàn bộ test Checkpoint 1 (tự động, không cần Ctrl+C)
```powershell
cd D:\github\Dynamics-Crm-DevKit\v5\DynamicsCrm.DevKit.Tests\AllConnectionTypes
.\checkpoint1\run-all-checkpoint1.ps1
# Hoặc truyền thêm TenantId để test luôn --tenantid:
.\checkpoint1\run-all-checkpoint1.ps1 -TenantId "<TENANT_ID>"
```
