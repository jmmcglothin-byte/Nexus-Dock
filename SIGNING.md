# SpectraDock Windows signing

Signing is off until the repository variable SPECTRADOCK_SIGNING is set to enabled.
The Windows workflow signs the application before making the portable ZIP, legacy executable and Inno installer. It then signs the completed installer. Each signing step requires a valid timestamped Authenticode signature before packaging or publication can continue.

1. Follow [Microsoft's setup guide](https://learn.microsoft.com/azure/artifact-signing/quickstart) to validate the publisher and create a Public Trust certificate profile. Check Azure pricing before creating resources.
2. Register an Entra application and grant its service principal the Artifact Signing Certificate Profile Signer role on that profile only. Use GitHub OIDC federated credentials for repo:jmmcglothin-byte/SpectraDock:ref:refs/heads/main and, for signed test builds, repo:jmmcglothin-byte/SpectraDock:ref:refs/heads/test with audience api://AzureADTokenExchange. Protect both branches and restrict workflow edits to trusted maintainers.
3. Set Actions secrets AZURE_CLIENT_ID, AZURE_TENANT_ID and AZURE_SUBSCRIPTION_ID. Set repository variables SIGNING_ENDPOINT (regional HTTPS endpoint), SIGNING_ACCOUNT and SIGNING_PROFILE. No private key goes in GitHub.
4. Set SPECTRADOCK_SIGNING to enabled. A missing or incorrect credential will now block publication. Push a fresh test commit, check both verification steps and inspect Digital Signatures on the downloaded installer and extracted EXE before promoting. Existing releases remain unchanged.

See [Microsoft's GitHub Action](https://github.com/Azure/artifact-signing-action) for the latest inputs.
