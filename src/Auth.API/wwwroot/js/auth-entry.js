(() => {
    const entry = document.querySelector(".auth-entry");
    if (!entry) return;

    const remember = entry.querySelector('input[name="rememberEmail"]');
    if (remember) {
        const email = remember.form.elements.email;
        const normalize = value => value.trim().toLowerCase();
        let selectedEmail = normalize(email.defaultValue);
        function clearChangedEmail() {
            if (selectedEmail && normalize(email.value) !== selectedEmail) remember.checked = false;
        }
        remember.addEventListener("change", () => {
            selectedEmail = normalize(email.value);
            if (remember.checked) remember.value = "true";
        });
        email.addEventListener("input", clearChangedEmail);
        email.addEventListener("change", clearChangedEmail);
        remember.form.addEventListener("submit", clearChangedEmail);
        clearChangedEmail();
    }

    for (const input of entry.querySelectorAll('input[type="password"]')) {
        const field = document.createElement("div");
        field.className = "auth-entry__password-field";
        input.before(field);
        field.append(input);

        const name = input.labels[0]?.textContent.trim().toLowerCase() || "adgangskode";
        const button = document.createElement("button");
        button.type = "button";
        button.className = "auth-entry__toggle";
        button.textContent = "Vis";
        button.setAttribute("aria-label", "Vis " + name);
        button.setAttribute("aria-controls", input.id);
        button.addEventListener("click", () => {
            const show = input.type === "password";
            input.type = show ? "text" : "password";
            button.textContent = show ? "Skjul" : "Vis";
            button.setAttribute("aria-label", button.textContent + " " + name);
        });
        field.append(button);
    }

    const confirmation = entry.querySelector("#confirmPassword");
    if (confirmation) {
        const password = entry.querySelector("#password");
        const message = entry.querySelector("#password-match");
        let touched = false;

        function compare() {
            const mismatch = confirmation.value !== "" && confirmation.value !== password.value;
            const error = mismatch ? "De to adgangskoder er forskellige." : "";
            confirmation.setCustomValidity(error);
            if (touched && mismatch) {
                confirmation.setAttribute("aria-invalid", "true");
                message.textContent = error;
            } else {
                confirmation.removeAttribute("aria-invalid");
                message.textContent = "";
            }
        }

        password.addEventListener("input", compare);
        confirmation.addEventListener("input", compare);
        for (const event of ["blur", "invalid"]) {
            confirmation.addEventListener(event, () => {
                touched = true;
                compare();
            });
        }
        confirmation.form.addEventListener("submit", event => {
            touched = true;
            compare();
            if (!confirmation.reportValidity()) event.preventDefault();
        });
    }

    const passkey = entry.querySelector("[data-passkey-endpoint]");
    if (passkey) {
        const status = entry.querySelector(".auth-entry__passkey-status");
        passkey.addEventListener("click", async () => {
            if (passkey.getAttribute("aria-disabled") === "true") return;
            if (!window.PublicKeyCredential || !navigator.credentials) {
                status.dataset.error = "";
                status.textContent = "Denne browser kan ikke bruge passkeys her. Prøv i en browser med passkey-understøttelse.";
                return;
            }

            passkey.setAttribute("aria-disabled", "true");
            delete status.dataset.error;
            status.textContent = "Følg anvisningen fra din enhed.";
            const { passkeyEndpoint, passkeyOperation, token, returnUrl } = passkey.dataset;
            try {
                const verify = passkeyOperation === "assert"
                    ? window.MercantecPasskeys.assertForMfa
                    : window.MercantecPasskeys.loginPasswordless;
                await verify(passkeyEndpoint + "/options", passkeyEndpoint + "/complete", token, returnUrl);
            } catch (error) {
                passkey.removeAttribute("aria-disabled");
                status.dataset.error = "";
                status.textContent = error.name === "NotAllowedError" || error.name === "AbortError"
                    ? "Bekræftelsen blev afbrudt. Du kan prøve igen."
                    : "Vi kunne ikke bekræfte din passkey. Prøv igen med en passkey, der er tilknyttet din konto.";
            }
        });
        window.addEventListener("pageshow", event => {
            if (!event.persisted) return;
            passkey.removeAttribute("aria-disabled");
            status.textContent = "";
            delete status.dataset.error;
        });
    }
})();
