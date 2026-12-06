(() => {
    const page = document.querySelector("[data-security-page]");
    if (!page) return;

    const { base, token } = page.dataset;

    function bindPasskeyAction(buttonId, statusId, perform, failedMessage) {
        const button = document.getElementById(buttonId);
        const status = document.getElementById(statusId);
        if (!button || !status) return;

        if (!window.PublicKeyCredential || !navigator.credentials) {
            button.disabled = true;
            status.textContent = "Brug en browser og en enhed, der understøtter passkeys.";
            return;
        }

        button.addEventListener("click", async () => {
            button.disabled = true;
            status.textContent = "Følg vejledningen på din enhed.";
            try {
                await perform();
            } catch (error) {
                button.disabled = false;
                status.textContent = error.name === "NotAllowedError" || error.name === "AbortError"
                    ? "Handlingen blev afbrudt. Du kan prøve igen."
                    : failedMessage;
                button.focus();
            }
        });
    }

    bindPasskeyAction("add-passkey-btn", "register-passkey-status", async () => {
        const name = document.getElementById("passkey-name").value.trim() || "Min passkey";
        await window.MercantecPasskeys.register(
            base + "/account/passkeys/register/options",
            base + "/account/passkeys/register/complete",
            token,
            name);
        window.location.assign(base + "/Account/Security?passkey_added=1");
    }, "Passkeyen kunne ikke registreres. Prøv igen eller vælg en anden enhed.");

    bindPasskeyAction("disable-totp-passkey-btn", "disable-passkey-status", () =>
        window.MercantecPasskeys.assertForMfa(
            base + "/account/mfa/totp/disable/passkey/options",
            base + "/account/mfa/totp/disable/passkey/complete",
            token,
            base + "/Account/Security?totp_disabled=1"),
        "Din passkey blev ikke godkendt. Din authenticator er stadig aktiv.");

    document.getElementById("copy-totp-secret")?.addEventListener("click", async () => {
        const secret = document.getElementById("totp-secret");
        const status = document.getElementById("copy-status");
        try {
            await navigator.clipboard.writeText(secret.textContent.trim());
            status.textContent = "Nøglen er kopieret.";
        } catch {
            const selection = window.getSelection();
            if (selection) {
                const range = document.createRange();
                range.selectNodeContents(secret);
                selection.removeAllRanges();
                selection.addRange(range);
            }
            status.textContent = "Kopiér den viste nøgle manuelt.";
        }
    });
})();
