mergeInto(LibraryManager.library, {
    SRAuthSupportsPrototypeShop: function() {
        return window.ShapeRuckusAuth && window.ShapeRuckusAuth.supportsPrototypeShop ? 1 : 0;
    },
    SRAuthUsesFirebaseEmulator: function() {
        return window.ShapeRuckusAuth && window.ShapeRuckusAuth.usesFirebaseEmulator ? 1 : 0;
    },
    SRAuthRequest: function(receiver, request, action, payload) {
        var target = UTF8ToString(receiver);
        var operation = UTF8ToString(action);
        var data = JSON.parse(UTF8ToString(payload));
        if (!window.ShapeRuckusAuth) {
            SendMessage(target, 'OnAuthReply', JSON.stringify({request: request, code: 'CONFIG_ERROR'}));
            return;
        }
        window.ShapeRuckusAuth.request(operation, data).then(function(reply) {
            if (reply) SendMessage(target, 'OnAuthReply', JSON.stringify(Object.assign({request: request}, reply)));
        });
    },
    SRAuthCancel: function() {
        if (window.ShapeRuckusAuth) window.ShapeRuckusAuth.cancel();
    },
    SRAccountOpen: function(receiver, value, password) {
        var target = UTF8ToString(receiver);
        var old = document.getElementById(target);
        if (old) { old.value = ''; old.remove(); }
        var input = document.createElement('input');
        input.id = target;
        input.type = password ? 'password' : 'text';
        input.value = UTF8ToString(value);
        input.autocomplete = 'off';
        input.spellcheck = false;
        input.autocapitalize = 'none';
        input.inputMode = password ? 'text' : 'email';
        input.setAttribute('aria-label', password ? '비밀번호' : '이메일');
        Object.assign(input.style, {position:'fixed',zIndex:'2147483647',boxSizing:'border-box',
            border:'0',outline:'none',margin:'0',padding:'0',color:'#ffffff',background:'#0f1626',fontSize:'18px'});
        input.addEventListener('input', function() { SendMessage(target, 'OnAccountValue', input.value); });
        var closed = false;
        var finish = function(submit, commit) {
            if (closed) return;
            closed = true;
            if (commit) SendMessage(target, 'OnAccountValue', input.value);
            input.value = ''; input.remove();
            if (commit) SendMessage(target, submit ? 'OnAccountSubmit' : 'OnAccountBlur', '');
        };
        input.srClose = function() { finish(false, false); };
        input.addEventListener('keydown', function(event) {
            if (event.key === 'Enter' && !event.isComposing) {
                event.preventDefault();
                finish(true, true);
            }
        });
        input.addEventListener('blur', function() { finish(false, true); });
        document.body.appendChild(input);
        input.focus();
    },
    SRAccountRect: function(receiver, x, y, width, height) {
        var input = document.getElementById(UTF8ToString(receiver));
        var canvas = Module.canvas.getBoundingClientRect();
        if (input) Object.assign(input.style, {left:canvas.left+x*canvas.width+'px',top:canvas.top+y*canvas.height+'px',
            width:width*canvas.width+'px',height:height*canvas.height+'px'});
    },
    SRAccountClose: function(receiver) {
        var input = document.getElementById(UTF8ToString(receiver));
        if (input) input.srClose();
    }
});
