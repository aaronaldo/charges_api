# Security Setup Guide

## Secrets Management

This application uses a secure configuration hierarchy to prevent secrets from being committed to version control:

### Configuration Priority (Highest → Lowest)
1. **Environment Variables** (Production)
2. **User Secrets** (Development)
3. **appsettings.json** (Safe defaults only)
4. **appsettings.[Environment].json** (Safe defaults only)

---

## Development Setup

### Initialize User Secrets

```bash
dotnet user-secrets init
```

### Set Development Secrets

```bash
# Set Stripe test API key (use sk_test_* prefix)
dotnet user-secrets set "Payment:StripeApiKey" "sk_test_YOUR_DEV_KEY"

# Set JWT secret (minimum 32 characters)
dotnet user-secrets set "Jwt:Secret" "your-dev-secret-key-min-32-chars-long"
```

### Verify Secrets Are Set

```bash
dotnet user-secrets list
```

---

## Production Setup

### Use Environment Variables

Set the following environment variables in your production environment (Docker, Azure App Service, Kubernetes, etc.):

```bash
PAYMENT_STRIPEAPIKEY=sk_live_YOUR_PROD_KEY
JWT_SECRET=your-prod-secret-key-min-32-chars-long
```

### Azure Key Vault Integration (Optional)

For Azure hosting, consider using Azure Key Vault:

1. Install NuGet package:
   ```bash
   dotnet add package Azure.Extensions.AspNetCore.Configuration.Secrets
   ```

2. Add to Program.cs (after `CreateBuilder`):
   ```csharp
   if (!builder.Environment.IsDevelopment())
   {
	   var keyVaultUrl = new Uri(Environment.GetEnvironmentVariable("KEYVAULT_URL") ?? 
		   throw new InvalidOperationException("KEYVAULT_URL not set"));
	   builder.Configuration.AddAzureKeyVault(
		   keyVaultUrl,
		   new DefaultAzureCredential());
   }
   ```

3. Ensure the application has Managed Identity or client credentials with Key Vault access.

---

## What's Changed

- ✅ Removed live API keys from `appsettings.json`
- ✅ Replaced with safe placeholder values
- ✅ Added `.gitignore` to prevent secrets from being committed
- ✅ Program.cs now reads from environment variables first (highest priority)
- ✅ Configuration chain supports User Secrets for development seamlessly

---

## Important Notes

- **Never commit real secrets** to version control, even in .env files
- **Use different secrets** for development, staging, and production
- **Rotate secrets regularly** in production
- **Monitor access logs** to secrets in production systems
- **Use managed identities** instead of connection strings where possible

