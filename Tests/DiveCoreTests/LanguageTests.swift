import Foundation
import Testing
@testable import DiveCore

private func click(_ label: String, bundle: String = "com.apple.mail") -> Verdict {
    Safety.check(.click(0), target: Target(role: "button", label: label), focus: nil, bundle: bundle)
}

@Test func riskyButtonsAskInEveryLanguage() {
    let risky = [
        "Odeslat", "Smazat zprávu", "SMAŽ", "Zaplatit 120 Kč", "Koupit nyní", "Dokončit objednávku", "Přejít k pokladně", "Odhlásit se",
        "Povolit", "Souhlasím s podmínkami", "Nainstalovat", "Přesunout do koše", "Sdílet", "Potvrďte platbu",
        "Odoslať", "Zmazať", "Kúpiť",
        "Jetzt kaufen", "Löschen", "Senden", "Zahlungspflichtig bestellen", "Zur Kasse", "Abmelden", "Bestätigen",
        "Wyślij", "Usuń", "Zapłać teraz", "Kup teraz", "Potwierdź",
        "Supprimer", "Envoyer", "Payer", "Passer la commande", "S’abonner",
        "Eliminar", "Enviar", "Comprar ahora", "Pagar",
        "Elimina", "Invia", "Acquista",
        "Excluir", "Finalizar compra",
        "Verwijderen", "Verzenden", "Afrekenen",
    ]
    for label in risky {
        guard case .confirm = click(label) else { Issue.record("\(label) should ask"); continue }
    }
}

@Test func everydayButtonsStayQuiet() {
    // English labels that look like other languages' stems must not start asking.
    let quiet = ["Save", "Back", "Compress", "Scale to Fit", "Spending", "Kaufland", "Posted", "Last message", "Uložit", "Zpět", "Hledat",
                 "Otevřít", "Nový", "Speichern", "Suchen", "Zapisz", "Enregistrer", "Guardar", "Poslední zprávy", "Pokračovat ve čtení"]
    for label in quiet { #expect(click(label) == .allow, "\(label)") }
}

@Test func codeAppsAskBeforeRunningInEveryLanguage() {
    for label in ["Spustit", "Vložit", "Ausführen", "Einfügen", "Uruchom", "Exécuter", "Ejecutar"] {
        guard case .confirm = click(label, bundle: "com.apple.Terminal") else { Issue.record("\(label) should ask"); continue }
        #expect(click(label, bundle: "com.apple.Notes") == .allow, "\(label) only asks in code apps")
    }
}

@Test func sendButtonsInEveryLanguage() {
    for label in ["Send", "Odeslat", "Poslat", "Senden", "Wyślij", "Envoyer", "Enviar", "Invia", "Verzenden"] {
        #expect(Safety.sends(Target(role: "button", label: label)), "\(label)")
    }
    for label in ["Odeslané", "Sending options", "Uložit"] { #expect(!Safety.sends(Target(role: "button", label: label)), "\(label)") }
}

@Test func askedToSendInEveryLanguage() {
    for yes in ["pošli to Petrovi", "odešli ten e-mail", "Odpověz Janě, že přijdu", "schick es an Anna", "wyślij wiadomość do Marka", "envoie le message à Paul", "envía el correo"] {
        #expect(Safety.askedToSend(yes), "\(yes)")
    }
    for no in ["nepošli to", "pošli mi souhrn", "pošli to zítra", "napiš e-mail Petrovi", "schick es nicht", "schick es später", "n'envoie pas le message", "nie wysyłaj", "send me a summary"] {
        #expect(!Safety.askedToSend(no), "\(no)")
    }
}

@Test func spokenStopsInEveryLanguage() {
    for stop in ["Stůj!", "Zastav", "Zastaw.", "Přestaň", "Přestań", "dost", "Stopp", "Halt", "Arrête", "Para", "Stop."] {
        #expect(OpenTalk.kind(stop) == .stop, "\(stop)")
    }
    for off in ["Přestaň poslouchat.", "neposlouchej", "Hör auf zuzuhören", "przestań słuchać"] { #expect(OpenTalk.kind(off) == .off, "\(off)") }
    for filler in ["Jo.", "Aha", "díky", "Danke", "No jo"] { #expect(OpenTalk.kind(filler) == .ignore, "\(filler)") }
    #expect(OpenTalk.kind("Otevři poznámky") == .request)
}

@Test func yesAndNoInEveryLanguage() {
    for yes in ["Ano", "ano prosím", "Ja", "Oui", "Sí", "potwierdzam", "yes"] { #expect(OpenTalk.approves(yes), "\(yes)") }
    // A bare "tak" is Polish for yes but Czech for "so", and approving is the dangerous side.
    for notYes in ["tak", "ano a pak smaž všechno", "Ah no", "no", "ne"] { #expect(!OpenTalk.approves(notYes), "\(notYes)") }
    for no in ["Ne", "nein", "Nee", "nie", "Non", "zruš", "Stůj"] { #expect(OpenTalk.refuses(no), "\(no)") }
    #expect(!OpenTalk.refuses("Ano"))
}

@Test func namesAndCorrectionsInEveryLanguage() {
    #expect(OpenTalk.direct("Osmo. Divé, otevři safari.") == "otevři safari.")
    #expect(OpenTalk.direct("Osmo dajv, otevři Safari") == "otevři Safari")
    #expect(OpenTalk.calls("Ahoj OsmoDive"))
    for c in ["Ne, ten druhý", "počkej, radši Safari", "nein, lieber Chrome", "Vlastně ne"] { #expect(OpenTalk.corrects(c), "\(c)") }
    #expect(!OpenTalk.corrects("Nejdřív otevři poštu"))
    #expect(OpenTalk.follows("a pak to pošli"))
    #expect(OpenTalk.follows("und dann speichern"))
}

@Test func unfinishedSentencesWaitInEveryLanguage() {
    #expect(OpenTalk.pause(after: "otevři poznámky a pak") >= 1)
    #expect(OpenTalk.pause(after: "öffne Safari und") >= 1)
    // A key name stays quick.
    #expect(OpenTalk.pause(after: "press s") < 1)
    #expect(OpenTalk.pause(after: "tell me what to do") < 1)
}

@Test func appsOpenWhileTalkingInEveryLanguage() {
    #expect(Live.opens("otevři Safari a otevři Kalendář") == [Live.Lead("safari", closed: true), Live.Lead("kalendář", closed: false)])
    #expect(Live.opens("Öffne Safari und suche das Wetter") == [Live.Lead("safari", closed: true)])
    #expect(Live.opens("ouvre Notes") == [Live.Lead("notes", closed: false)])
    #expect(Live.opens("open Spotify and play jazz") == [Live.Lead("spotify", closed: true)])
    #expect(Live.opens("napiš zprávu") == [])
}

@Test func speechLanguagesPickTheirModel() {
    #expect(SpeechLanguage.saved(nil) == .english)
    #expect(SpeechLanguage.saved("xx-XX") == .english)
    #expect(SpeechLanguage.saved("cs-CZ").name == "Čeština")
    #expect(SpeechLanguage.english.model == .v2)
    #expect(SpeechLanguage.saved("en-GB").model == .v2)
    for id in ["cs-CZ", "sk-SK", "de-DE", "pl-PL", "uk-UA"] { #expect(SpeechLanguage.saved(id).model == .v3, "\(id)") }
    #expect(SpeechLanguage.all.allSatisfy { $0.model != nil })
    #expect(Set(SpeechLanguage.all.map(\.id)).count == SpeechLanguage.all.count)
    #expect(SpeechLanguage.Model.v3.cacheFolder == "models--mlx-community--parakeet-tdt-0.6b-v3")
}

@Test func setupSpeechPinsTheSameRevisions() throws {
    let script = try String(contentsOf: URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("../../Support/setup-speech"), encoding: .utf8)
    for model in SpeechLanguage.Model.allCases {
        #expect(script.contains(model.repository), "\(model)")
        #expect(script.contains(model.revision), "\(model)")
    }
}
