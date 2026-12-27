'use strict';

const { contextBridge, ipcRenderer, webUtils } = require('electron');

let droppedPaths = [];
window.addEventListener('drop', event => {
  droppedPaths = Array.from(event.dataTransfer?.files ?? [], file => webUtils.getPathForFile(file));
}, true);

contextBridge.exposeInMainWorld('xc2WebView', {
  postMessage: message => ipcRenderer.send('xc2:message', { message }),
  postMessageWithAdditionalObjects: message => {
    ipcRenderer.send('xc2:message', { message, paths: droppedPaths });
    droppedPaths = [];
  },
  addEventListener: (type, callback) => {
    if (type === 'message' && typeof callback === 'function')
      ipcRenderer.on('xc2:post', (_event, data) => callback({ data }));
  }
});