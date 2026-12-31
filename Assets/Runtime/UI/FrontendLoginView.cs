using System;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        Button loginLanguage, showPassword;

        void BuildLogin()
        {
            loginRoot = FFView.InstantiateClass("ui/views/Login", "ff-login-screen");
            // Keep Return routed through the form without preselecting an action.
            loginRoot.focusable = true;
            loginRoot.tabIndex = -1;
            Root.Insert(0, loginRoot);
            loginBackground = FFView.RequireClass<VisualElement>(loginRoot, "ff-login-art");
            loginPanel = FFView.RequireClass<VisualElement>(loginRoot, "ff-login-panel");
            var userCaption = FFView.RequireClass<Label>(loginPanel, "ff-login-user-caption");
            var passwordCaption = FFView.RequireClass<Label>(loginPanel, "ff-login-password-caption");
            userCaption.text = FFStyle.Caption(T("ui.login.username", "USERNAME :"));
            passwordCaption.text = FFStyle.Caption(T("ui.login.password", "PASSWORD :"));
            AutoFit(userCaption);
            AutoFit(passwordCaption);
            username = FFView.RequireClass<TextField>(loginPanel, "ff-login-username");
            password = FFView.RequireClass<TextField>(loginPanel, "ff-login-password");
            BindTextEditing(username);
            BindTextEditing(password);
            submit = BindLoginButton("ff-login-submit", T("ui.login.submit", "LOG IN"), Login);
            string languageName = language == "ru" ? T("ui.option.language.russian", "RUSSIAN") : T("ui.option.language.english", "ENGLISH");
            loginLanguage = BindLoginButton("ff-login-language", T("ui.login.language_value", "LANGUAGE: {language}")
                .Substitute("{language}", languageName), SwitchLanguage);
            BindLoginButton("ff-login-registration", T("ui.login.register", "HOW TO REGISTER?"), Registration);
            BindLoginProfileViews();
            BuildAccountControls();
            BuildServerBrowser();
        }

        Button BindLoginOption(string role, string text, Action clicked)
        {
            var button = FFView.RequireClass<Button>(accountControls, role);
            var caption = FFView.RequireClass<Label>(button, "ff-login-option-caption");
            caption.text = text;
            AutoFit(caption);
            BindLoginClick(button, clicked);
            return button;
        }

        void SetPasswordVisible(bool visible)
        {
            password.isPasswordField = !visible;
            showPassword.EnableInClassList("ff-login-option--checked", visible);
        }

        Button BindLoginButton(string role, string text, Action clicked)
        {
            var button = FFView.RequireClass<Button>(loginPanel, role);
            button.text = FFStyle.Caption(text);
            BindLoginClick(button, clicked);
            AutoFit(button);
            return button;
        }

        void BindLoginClick(Button button, Action action)
        {
            button.clicked += () =>
            {
                if (busy || modal != null) return;
                PlayUiSound("button");
                action();
            };
        }
    }
}
