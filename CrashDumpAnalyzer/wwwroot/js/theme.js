const themePreference = {
    get() {
        try {
            const cookie = document.cookie.split(';').map(part => part.trim()).find(part => part.startsWith('theme='));
            const theme = cookie ? cookie.slice('theme='.length) : null;
            return theme === 'light' || theme === 'dark' ? theme : null;
        } catch (error) {
            console.error('Could not read the theme cookie.', error);
            return null;
        }
    },
    set(theme) {
        try {
            document.cookie = `theme=${theme}; Max-Age=31536000; Path=/; SameSite=Lax${location.protocol === 'https:' ? '; Secure' : ''}`;
            return this.get() === theme;
        } catch (error) {
            console.error('Could not save the theme cookie.', error);
            return false;
        }
    }
};

(() => {
    let theme = themePreference.get();
    try {
        const previousTheme = localStorage.getItem('theme');
        if (theme && previousTheme !== null) {
            localStorage.removeItem('theme');
        } else if (!theme && (previousTheme === 'light' || previousTheme === 'dark')) {
            theme = previousTheme;
            if (themePreference.set(theme)) {
                localStorage.removeItem('theme');
            } else {
                console.error('Could not migrate the theme preference: cookies may be disabled.');
            }
        }
    } catch (error) {
        console.error('Could not migrate the previous theme preference.', error);
    }

    const systemTheme = window.matchMedia('(prefers-color-scheme: dark)');
    const applyTheme = value => {
        document.documentElement.setAttribute('data-bs-theme', value);
        const checkbox = document.getElementById('flexSwitchCheckDefault');
        if (checkbox) checkbox.checked = value === 'dark';
    };
    applyTheme(theme || (systemTheme.matches ? 'dark' : 'light'));
    systemTheme.addEventListener('change', event => {
        if (theme || themePreference.get()) return;
        applyTheme(event.matches ? 'dark' : 'light');
        document.dispatchEvent(new Event('themechange'));
    });
})();
