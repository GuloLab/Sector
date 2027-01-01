use crate::geometry::{RectI, Thickness};
use crate::i18n;

/// Tâche planifiée qui lance Sector en administrateur à l'ouverture de session.
pub struct AdminTask;

impl AdminTask {
    pub fn is_protected(exe: &str, protected_folders: &[&str]) -> bool {
        let exe_low = exe.to_lowercase();
        protected_folders.iter().any(|f| {
            if f.is_empty() {
                return false;
            }
            let prefix = format!("{}\\", f.trim_end_matches('\\').to_lowercase());
            exe_low.starts_with(&prefix)
        })
    }

    pub fn xml(exe: &str, user: &str) -> String {
        let u = xml_escape(user);
        let e = xml_escape(exe);
        format!(
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n  \
             <Triggers><LogonTrigger><UserId>{u}</UserId></LogonTrigger></Triggers>\n  \
             <Principals><Principal id=\"Author\"><UserId>{u}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n  \
             <Settings>\n    \
             <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n    \
             <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n    \
             <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n    \
             <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\n    \
             <Priority>5</Priority>\n  \
             </Settings>\n  \
             <Actions Context=\"Author\"><Exec><Command>{e}</Command><Arguments>{}</Arguments></Exec></Actions>\n\
             </Task>\n",
            crate::ui_logic::Startup::ARGUMENT
        )
    }
}

fn xml_escape(s: &str) -> String {
    let _ = (RectI::default(), Thickness::default(), i18n::t(""));
    s.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('"', "&quot;")
        .replace('\'', "&apos;")
}
