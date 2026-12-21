import Foundation

/// The words OsmoDive's own rules look for, in the languages it listens in, so that a Czech or German
/// button, or a spoken "stůj", counts the same as its English twin. Apps show their buttons in the
/// language of the Mac, not the language the owner speaks, so every list counts in every language at once.
///
/// Matching ignores case and accents: "Smazat", "smazat" and "SMAŽ" meet the same entry.
/// An entry ending in `*` matches the start of a word, for languages that change word endings
/// ("odesl*" is odeslat, odeslání, odešlete). Every other entry is a whole word or phrase.
///
/// A wrong word in `risky` or `runs` only costs one extra question. A missing one lets a click through
/// without a question, so when in doubt a word goes in. `approvals` is the other way round: keep it short.
public enum Words {
    /// Folds case and accents the way every list here is matched. Letters that are not accented forms,
    /// such as ł or ß, stay as they are.
    public static func fold(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()
    }

    /// A regular expression for whole words and `*` stems, for folded text.
    static func pattern(_ entries: [String]) -> String {
        let parts = entries.map { entry -> String in
            let stem = entry.hasSuffix("*")
            let word = fold(stem ? String(entry.dropLast()) : entry)
            let escaped = NSRegularExpression.escapedPattern(for: word).replacingOccurrences(of: " ", with: #"\s+"#)
            return stem ? escaped + #"\w*"# : escaped
        }
        return #"(?<!\w)(?:"# + parts.joined(separator: "|") + #")(?!\w)"#
    }

    static func set(_ entries: [String]) -> Set<String> { Set(entries.map { OpenTalk.key(fold($0)) }) }

    // MARK: buttons that send, pay, delete or give something away

    /// Button labels that ask first. English lives in Safety.risky, unchanged.
    static let risky: [String] = [
        // Czech
        "odesl*", "poslat", "pošli", "pošlete", "přeposl*", "přepošl*", "odpovědět všem", "smaz*", "smaž*", "vymaz*", "vymaž*",
        "odstran*", "odstraň*", "koš", "koše", "koši", "zahod*", "neukládat", "neukládej*", "zaplat*", "platb*", "koupit", "kup", "kupte",
        "nakoup*", "objedn*", "pokladn*", "předplat*", "zrušit odběr", "převést", "převeď*", "převod*", "darov*", "publik*",
        "zveřejn*", "sdílet", "sdílej*", "pozvat", "pozvi*", "potvrd*", "potvrď*", "schval*", "schvál*", "přijmout", "přijímám",
        "souhlas*", "autoriz*", "povol*", "udělit", "nainstal*", "instalovat", "odinstal*", "resetovat", "obnovit nastavení",
        "formátovat", "naformát*", "odhlás*", "vypnout", "restartovat", "sloučit", "přepsat", "nahradit", "nahraď*",
        // Slovak
        "odosl*", "odošl*", "zmaz*", "zmaž*", "kôš", "koša", "zaplať*", "kúpiť", "kúp", "kúpte", "predplat*", "previesť", "prevod*",
        "zdieľ*", "pozvať", "súhlas*", "prijať", "odinštal*", "nainštal*", "odhlás*", "vypnúť", "reštartovať", "zlúčiť", "prepísať",
        // German
        "senden", "sende", "absenden", "abschicken", "schicken", "versend*", "allen antworten", "weiterleiten", "lösch*", "entfern*",
        "papierkorb", "verwerf*", "nicht speichern", "bezahl*", "zahlen", "zahlungspflichtig*", "kauf", "kaufen", "kaufe", "bestell*", "zur kasse",
        "kasse", "abonnier*", "kündig*", "überweis*", "abheben", "spenden", "einreichen", "veröffentlich*", "posten", "teilen",
        "einladen", "bestätig*", "genehmig*", "akzeptier*", "zustimm*", "autorisier*", "erlaub*", "gewähr*", "installier*",
        "deinstallier*", "zurücksetz*", "formatier*", "abmeld*", "herunterfahr*", "neu starten", "neustart*", "zusammenführ*",
        "überschreib*", "ersetz*",
        // Polish
        "wyślij", "wysłać", "wyślę", "przekaż dalej", "odpowiedz wszystkim", "usuń", "usun*", "kosz", "odrzuć", "nie zapisuj",
        "zapłać", "zapłac*", "płatnoś*", "kup", "kupić", "kupuj*", "zamów", "zamówi*", "zamówienie", "subskryb*", "przelew*",
        "przelej", "wypłać", "wypłac*", "przekaż darowiznę", "opublikuj*", "udostępnij*", "zaproś", "zapros*", "potwierdź*",
        "potwierdz*", "zatwierdź*", "zatwierdz*", "akceptuj*", "zgadzam się", "autoryzuj*", "zezwól", "zezwol*", "zainstaluj*",
        "odinstaluj*", "resetuj*", "sformatuj*", "wyloguj*", "wyłącz*", "uruchom ponownie", "scal", "scalić", "nadpisz*", "zastąp*",
        // French
        "envoyer", "envoie", "envoyez", "répondre à tous", "transférer", "supprim*", "effac*", "corbeille", "ne pas enregistrer",
        "payer", "paie*", "paiement", "achet*", "commander", "passer la commande", "s'abonner", "se désabonner", "virement",
        "retirer", "faire un don", "soumettre", "publier", "partager", "inviter", "confirm*", "approuv*", "accepter", "j'accepte",
        "autoris*", "installer", "désinstaller", "réinitialis*", "formater", "se déconnecter", "déconnexion", "éteindre",
        "redémarrer", "fusionner", "écraser", "remplacer",
        // Spanish
        "enviar", "envía", "responder a todos", "reenviar", "elimin*", "borrar", "borra", "papelera", "descartar", "no guardar",
        "pagar", "paga", "comprar", "compre", "realizar pedido", "tramitar pedido", "suscrib*", "transferir", "retirar", "donar", "publicar",
        "compartir", "invitar", "confirmar", "aprobar", "aceptar", "autorizar", "permitir", "instalar", "desinstalar",
        "restablecer", "formatear", "cerrar sesión", "apagar", "reiniciar", "fusionar", "sobrescribir", "reemplazar",
        // Italian
        "invia", "inviare", "rispondi a tutti", "inoltra", "elimina", "cancella", "cestino", "scarta", "non salvare", "pagare",
        "acquista", "compra", "ordina", "procedi all'ordine", "cassa", "abbonati", "trasferisci", "preleva", "dona", "pubblica",
        "condividi", "invita", "conferma", "approva", "accetta", "autorizza", "consenti", "installa", "disinstalla", "ripristina",
        "formatta", "disconnetti", "spegni", "riavvia", "unisci", "sovrascrivi", "sostituisci",
        // Portuguese
        "encaminhar", "excluir", "apagar", "lixeira", "não salvar", "não guardar", "finalizar compra", "assinar", "sacar", "doar",
        "compartilhar", "partilhar", "convidar", "aceitar", "redefinir", "formatar", "terminar sessão", "desligar", "mesclar",
        "substituir", "sobrescrever",
        // Dutch
        "verzenden", "verstuur", "versturen", "allen beantwoorden", "doorsturen", "verwijder*", "prullenbak", "niet bewaren",
        "betaal", "betalen", "kopen", "koop", "bestel*", "afrekenen", "abonneer*", "overmaken", "doneer*", "publiceer*", "delen",
        "uitnodigen", "bevestig*", "goedkeur*", "accepteer*", "akkoord", "toestaan", "installeer*", "herstellen", "formatteer*",
        "afmelden", "uitloggen", "uitschakelen", "herstarten", "samenvoegen", "overschrijven", "vervangen",
    ]

    /// In apps that run code, these buttons start or paste something. English lives in Safety.runs.
    static let runs: [String] = [
        "spustit", "spusť*", "spust*", "vložit", "vlož*", "pokračovat", "pokračuj*", "přehrát", "ladit",   // Czech
        "spustiť", "vložiť", "pokračovať",                                                               // Slovak
        "ausführen", "starten", "einfügen", "fortfahren", "weiter", "abspielen",                         // German
        "uruchom*", "wykonaj", "wklej", "kontynuuj",                                                     // Polish
        "exécuter", "lancer", "coller", "continuer", "démarrer",                                         // French
        "ejecutar", "iniciar", "pegar", "continuar",                                                     // Spanish
        "esegui", "avvia", "incolla", "continua",                                                        // Italian
        "executar", "colar",                                                                             // Portuguese
        "uitvoeren", "plakken", "doorgaan",                                                              // Dutch
    ]

    /// A label that starts with one of these sends a message. English lives in Safety.sends.
    static let sendButtons: [String] = [
        "odeslat", "poslat", "odoslať", "senden", "absenden", "wyślij", "envoyer", "enviar", "invia", "verzenden", "versturen",
    ]

    // MARK: what the owner says

    /// Spoken verbs that ask to send, reply or forward, for Safety.askedToSend.
    static let sendVerbs: [String] = [
        "send", "reply", "respond", "forward",
        "pošli", "pošlete", "odešli", "odešlete", "poslat", "odeslat", "odpověz", "odpovězte", "odpovědět", "přepošli", "přeposlat",
        "odošli", "odoslať", "odpovedz",
        "sende", "senden", "schick", "schicke", "schicken", "antworte", "leite",
        "wyślij", "wysłać", "odpowiedz", "przekaż",
        "envoie", "envoyez", "envoyer", "réponds", "répondez", "transfère",
        "envía", "envíe", "enviar", "responde", "reenvía",
        "invia", "manda", "rispondi", "inoltra",
        "envie", "responda", "encaminha",
        "stuur", "verstuur", "antwoord",
    ]
    /// A no up to four words before the verb, for Safety.askedToSend. Czech and Slovak say no with a "ne" on the verb itself,
    /// such as "neposílej", which is simply not a send verb.
    static let sendNo: [String] = ["don", "dont", "not", "never", "won", "cannot", "can", "nie", "não", "non", "kein"]
    /// German, French and Dutch put the no after the verb: "schick es nicht", "n'envoie pas", "stuur het niet".
    static let sendNoAfter: [String] = ["nicht", "pas", "niet"]
    /// Words after the verb that put the send off, for Safety.askedToSend.
    static let sendLater: [String] = [
        "yet", "later", "tomorrow", "when", "after", "tonight",
        "později", "zítra", "až", "neskôr", "zajtra", "später", "morgen", "wenn", "później", "jutro", "plus", "tard", "demain",
        "luego", "mañana", "cuando", "dopo", "domani", "quando", "depois", "amanhã", "straks",
    ]
    /// "Send me", "pošli mi": the owner asks for something to come to them.
    static let sendToMe: [String] = ["me", "us", "mi", "mně", "mne", "nám", "mir", "uns", "moi", "nous", "nam"]

    /// A whole answer that says yes to a question. Only holding right Option answers, never the open microphone.
    static let approvals: [String] = [
        "yes", "yes please", "yeah", "yep", "do it", "go ahead", "confirm",
        "ano", "jo", "ano prosím", "udělej to", "potvrdit", "potvrzuji", "potvrzuju",     // Czech
        "áno", "hej", "urob to", "potvrdiť",                                              // Slovak
        "ja", "ja bitte", "mach es", "mach das", "bestätigen",                            // German
        "tak proszę", "zrób to", "potwierdź", "potwierdzam",                              // Polish: a bare "tak" is "so" in Czech
        "oui", "oui s'il te plaît", "vas-y", "confirmer", "je confirme",                  // French
        "sí", "sí por favor", "hazlo", "adelante", "confirmar", "confirmo",               // Spanish
        "sì", "fallo", "vai", "conferma", "confermo",                                     // Italian
        "sim", "faz isso", "confirmo",                                                    // Portuguese
        "doe het", "bevestig",                                                            // Dutch
    ]
    /// A whole answer that says no. The open microphone may say no, never yes.
    static let refusals: [String] = [
        "no", "nope", "no thanks", "don t", "cancel",
        "ne", "ne díky", "ne děkuji", "nedělej to", "zruš", "zrušit",
        "nie", "nein", "nein danke", "non", "non merci", "não", "nee", "nej", "nem",
        "nerob to", "nie rób tego", "lass es", "annuler", "cancelar", "annulla", "anuluj",
    ]
    /// A whole utterance that stops the work.
    static let stops: [String] = [
        "stop", "stop it", "stop now", "stop that", "cancel", "cancel that", "wait", "wait stop", "never mind", "nevermind", "please stop",
        // Czech. Parakeet v3 can mistake a lone Czech word for Polish: "zastaw" is "zastav" heard that way.
        "stůj", "zastav", "zastaw", "zastav to", "přestaň", "dost", "počkej", "zruš to", "nech toho", "konec",
        "stoj", "prestaň", "počkaj",                                                                       // Slovak
        "stopp", "halt", "anhalten", "hör auf", "warte", "abbrechen",                                      // German
        "stój", "zatrzymaj", "przestań", "czekaj", "anuluj",                                               // Polish
        "arrête", "arrêtez", "attends", "annule",                                                          // French
        "para", "alto", "detente", "espera", "cancela",                                                    // Spanish
        "ferma", "fermati", "aspetta", "annulla", "basta",                                                 // Italian
        "pare",                                                                                            // Portuguese
        "wacht", "annuleer",                                                                               // Dutch
    ]
    /// A whole utterance that ends hands-free.
    static let offs: [String] = [
        "stop listening", "go to sleep", "hands free off", "turn off hands free", "turn hands free off", "dive stop listening",
        "osmo dive stop listening", "stop hands free",
        "přestaň poslouchat", "neposlouchej", "vypni handsfree", "vypni hands free",
        "prestaň počúvať", "hör auf zuzuhören", "nicht mehr zuhören", "przestań słuchać", "arrête d'écouter",
        "deja de escuchar", "smetti di ascoltare", "para de ouvir", "stop met luisteren",
    ]
    /// A whole utterance that is not a request: someone agreeing, thanking or thinking aloud.
    static let fillers: [String] = [
        "yeah", "yes", "yep", "no", "nope", "ok", "okay", "um", "uh", "hmm", "mm", "mhm", "mm hmm", "uh huh", "oh", "ah",
        "so", "and", "well", "right", "alright", "all right", "cool", "nice", "wow", "hello", "hi", "hey", "bye", "thanks", "thank you", "i", "you", "the",
        "jo", "jo jo", "no jo", "hm", "aha", "ehm", "ano", "ne", "dobře", "jasně", "díky", "děkuju", "děkuji", "ahoj", "čau", "takže",
        "ja", "nein", "äh", "ähm", "also", "gut", "danke", "hallo", "tschüss",
        "tak", "nie", "dobra", "dzięki", "cześć",
        "oui", "non", "euh", "bon", "merci", "salut", "bonjour", "d'accord",
        "sí", "eh", "bueno", "vale", "gracias", "hola",
    ]
    /// The owner changes the running work: "ne, ten druhý", "nein, Safari stattdessen".
    static let corrections: [String] = [
        "ne", "počkej", "vlastně", "radši", "místo toho", "spíš", "jinak",
        "nein", "warte", "eigentlich", "stattdessen", "lieber",
        "nie", "czekaj", "właściwie", "zamiast",
        "non", "attends", "plutôt", "en fait",
        "espera", "mejor", "en vez", "en lugar",
    ]
    /// The words only follow the running work: "a pak to pošli", "und dann".
    static let follows: [String] = ["a pak", "pak", "potom", "a potom", "und dann", "dann", "danach", "potem", "a potem", "puis", "ensuite", "et puis", "luego", "después", "y luego", "poi", "e poi"]
    /// Ending on one of these, the owner is only drawing breath.
    static let unfinished: [String] = [
        // No single letters but "a", and no English words such as "do" or "die": a key name like "s" must not wait longer.
        "pak", "potom", "na", "ve", "se", "ze", "ke", "při", "nebo", "ale", "že", "který", "která", "jako", "můj", "moje",
        "und", "dann", "der", "das", "ein", "eine", "zu", "für", "mit", "auf", "oder", "aber", "mein", "meine",
        "dla", "oraz", "lub", "mój",
        "et", "puis", "le", "la", "les", "une", "du", "des", "à", "pour", "avec", "dans", "sur", "ou", "mais", "mon",
        "luego", "los", "las", "una", "para", "pero",
    ]

    /// Words that open an app at the start of a sentence, for Live.
    static let openVerbs: [String] = [
        "open", "launch", "otevři", "otevřete", "otevřít", "spusť", "spusťte", "otvor", "otvorte", "spusti", "öffne", "öffnen",
        "starte", "otwórz", "ouvre", "ouvrez", "lance", "abre", "abra", "abrir", "apri", "avvia",
    ]
    /// Words that join two requests, for Live.
    static let joins: [String] = ["and", "then", "a", "pak", "potom", "und", "dann", "i", "potem", "et", "puis", "y", "luego", "e", "poi", "en"]
    /// Little words between the verb and the app name, for Live.
    static let articles: [String] = ["the", "my", "den", "die", "das", "mein", "meine", "le", "la", "les", "mon", "ma", "el", "mi", "il", "lo"]
}
