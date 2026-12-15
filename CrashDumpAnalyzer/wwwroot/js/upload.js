(() => {
    const form = document.getElementById('upload-form');
    const field = document.getElementById('files-field');
    const label = document.getElementById('files-label');
    const labelText = document.getElementById('files-label-text');
    const progressContainer = document.getElementById('files-progress-container');
    const progress = document.getElementById('files-progress');
    const status = document.getElementById('upload-status');
    const defaultText = labelText.textContent;
    let uploading = false;

    function setDropZone(text, state) {
        labelText.textContent = text;
        label.classList.toggle('upload-active', state === 'uploading');
        label.classList.toggle('drop-active', state === 'dragging');
        label.setAttribute('aria-busy', state === 'uploading' ? 'true' : 'false');
    }

    function showError(message) {
        status.textContent = message;
        status.className = 'alert alert-danger mt-2';
        status.hidden = false;
    }

    function resetUpload() {
        uploading = false;
        field.disabled = false;
        field.value = '';
        progress.style.width = '0';
        progressContainer.setAttribute('aria-valuenow', '0');
        progressContainer.hidden = true;
        setDropZone(defaultText, 'idle');
    }

    function submitFiles() {
        if (uploading || field.files.length === 0) return;
        uploading = true;
        status.hidden = true;
        field.disabled = true;
        progress.style.width = '0';
        progressContainer.setAttribute('aria-valuenow', '0');
        progressContainer.hidden = false;
        setDropZone('Uploading dump files...', 'uploading');

        const data = new FormData();
        for (const file of field.files) {
            data.append(field.name, file, file.name);
        }

        const request = new XMLHttpRequest();
        request.upload.addEventListener('progress', event => {
            if (event.lengthComputable) {
                const percentage = Math.round(event.loaded / event.total * 100);
                progress.style.width = percentage + '%';
                progressContainer.setAttribute('aria-valuenow', percentage.toString());
            }
        });
        request.addEventListener('load', () => {
            const succeeded = request.status === 201;
            const errorMessage = request.status
                ? request.status + ': ' + request.statusText + (request.responseText ? '\n' + request.responseText : '')
                : 'The upload could not be completed. Check your connection and try again.';
            resetUpload();
            if (succeeded) {
                location.reload();
            } else {
                showError(errorMessage);
            }
        });
        request.addEventListener('error', () => {
            resetUpload();
            showError('The upload could not be completed. Check your connection and try again.');
        });
        request.open(form.method, form.action, true);
        request.send(data);
    }

    form.addEventListener('submit', event => {
        event.preventDefault();
        submitFiles();
    });
    field.addEventListener('change', submitFiles);
    for (const type of ['dragover', 'dragenter', 'dragleave', 'drop']) {
        label.addEventListener(type, event => {
            event.preventDefault();
            event.stopPropagation();
            if (uploading) return;
            if (type === 'dragover' || type === 'dragenter') {
                setDropZone('Drop the dump files to upload them.', 'dragging');
            } else if (type === 'dragleave') {
                if (!label.contains(event.relatedTarget)) setDropZone(defaultText, 'idle');
            } else {
                setDropZone(defaultText, 'idle');
                field.files = event.dataTransfer.files;
                submitFiles();
            }
        });
    }
})();
