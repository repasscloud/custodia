# Testing email with real accounts
For developers. Automatic tests cover every service and way of sending, but they use imitated answers and local mail servers. This test sends real email, so it is off unless you ask for it, and it never runs in CI.

## Run it
1. Create a file **outside this repository**. It holds passwords, so do not commit or share it.

   ```json
   {
     "recipient": "you@example.com",
     "accounts": [
       { "provider": "Mailgun", "method": "Api", "region": "EU", "domain": "mg.example.com", "secret": "...", "from": "Custodia <custodia@mg.example.com>" },
       { "provider": "Custom", "method": "Smtp", "host": "mail.example.com", "port": 587, "security": "StartTls", "userName": "...", "secret": "...", "from": "custodia@example.com" }
     ]
   }
   ```

   Use the names listed by `emailProviders` in `GET /api/settings`. Microsoft Graph is `"method": "Microsoft365"`.
2. Use an inbox that you own. Each account sends it one email with text, HTML and an attachment.
3. Run:

   ```sh
   dotnet build -c Release
   CUSTODIA_LIVE_EMAIL=~/custodia-live.json dotnet tests/Custodia.ApiTests/bin/Release/net10.0/Custodia.ApiTests.dll \
     -class Custodia.ApiTests.LiveEmailTests -showLiveOutput
   ```

4. Check that each email arrived with its accents and attachment, then record it below. Delete the file and any keys made for it.

## Results
**No real account has been used yet.**

| Service | API or Graph | SMTP |
| --- | --- | --- |
| Mailgun | Not yet | Not yet |
| SendGrid | Not yet | Not yet |
| Amazon SES | Not yet. Accepted by a simulator of AWS | Not yet |
| Postmark | Not yet | Not yet |
| Resend | Not yet | Not yet |
| SMTP2GO | Not yet | Not yet |
| Brevo | Not yet | Not yet |
| SparkPost | Not offered | Not yet |
| Mailjet | Not yet | Not yet |
| Microsoft 365 | Not yet | Not yet |
| Google Workspace | Not offered | Not yet |
| Another mail server | Does not apply | Mailpit in a container, encrypted and with a password |
